#!/usr/bin/env python3
"""watch.py <out.csv> [seconds of baseline]: once a second, what the games and the whole Mac use. macOS only, reads and changes nothing.

For each game: memory footprint, processor use (100 = one core), disk bytes. For the Mac: processor use of all cores, the kernel's
free-memory percentage and pressure level, swap, pages swapped, GPU use, disk. Ends when no game was seen for 8 s, or after 60 minutes, which it says."""
import csv, ctypes, os, re, subprocess, sys, time

lib = ctypes.CDLL('/usr/lib/libSystem.dylib', use_errno=True)
class Usage(ctypes.Structure):  # rusage_info_v4, up to the fields used here
    _fields_ = [('uuid', ctypes.c_uint8 * 16)] + [(n, ctypes.c_uint64) for n in (
        'user', 'system', 'pkg_wakeups', 'int_wakeups', 'pageins', 'wired', 'resident', 'footprint', 'start', 'exit', 'child_user', 'child_system',
        'child_pkg', 'child_int', 'child_pageins', 'child_elapsed', 'read', 'written')] + [('rest', ctypes.c_uint64 * 40)]
class Timebase(ctypes.Structure):
    _fields_ = [('numer', ctypes.c_uint32), ('denom', ctypes.c_uint32)]
base = Timebase(); lib.mach_timebase_info(ctypes.byref(base))

def usage(pid):
    u = Usage()
    if lib.proc_pid_rusage(pid, 4, ctypes.byref(u)) != 0: return None
    return (u.user + u.system) * base.numer / base.denom / 1e9, u.footprint / 2**20, u.read / 2**20, u.written / 2**20

def ticks():
    n = ctypes.c_uint32(4); t = (ctypes.c_uint32 * 4)()
    lib.host_statistics(lib.mach_host_self(), 3, ctypes.byref(t), ctypes.byref(n))
    return list(t)  # user, system, idle, nice

def run(*a): return subprocess.run(a, capture_output=True, text=True).stdout
def games():
    found = {}
    for line in run('pgrep', '-fl', 'RimWorld.*-savedatafolder').splitlines():
        pid, _, command = line.partition(' ')
        role = re.search(r'/run([12])/results/.*profiles/([a-z]+)', command)
        if role and '/MacOS/' in command.split(' -')[0]: found[role[1] + role[2]] = int(pid)
    return found

out = csv.writer(open(sys.argv[1], 'w', newline=''))
ROLES = ('1host', '1client', '2host', '2client')
out.writerow(['time', 'phase'] + [r + k for r in ROLES for k in ('_mb', '_cpu', '_read', '_written')] + 'cpu_all free_pct pressure swap_mb swapins swapouts gpu_pct gpu_mb'.split())
baseline = int(sys.argv[2]) if len(sys.argv) > 2 else 0
start = last = time.monotonic(); seen_at = None; before = {}; cpu = ticks()
while time.monotonic() - start < 3600:
    time.sleep(max(0, last + 1 - time.monotonic())); now = time.monotonic(); step = now - last; last = now
    row = []; found = games()
    if found: seen_at = now
    for role in ROLES:
        u = usage(found[role]) if role in found else None
        old = before.get(role)
        if u is None: row += [''] * 4; before.pop(role, None)
        else:
            old = old if old and old[0] == found[role] else (found[role], u)
            row += [round(u[1]), round((u[0] - old[1][0]) / step * 100), round(u[2] - old[1][2], 1), round(u[3] - old[1][3], 1)]
            before[role] = (found[role], u)
    new = ticks(); d = [(a - b) % 2**32 for a, b in zip(new, cpu)]; cpu = new
    vm = run('vm_stat'); gpu = run('ioreg', '-r', '-d', '1', '-c', 'IOAccelerator')
    num = lambda pattern, text: (re.search(pattern, text) or [None, ''])[1]
    swap = num(r'used = ([\d.]+)M', run('sysctl', '-n', 'vm.swapusage'))
    out.writerow([time.strftime('%H:%M:%S'), 'games' if found else 'none', *row, round(100 * (1 - d[2] / max(1, sum(d)))),
        run('sysctl', '-n', 'kern.memorystatus_level').strip(), run('sysctl', '-n', 'kern.memorystatus_vm_pressure_level').strip(), swap,
        num(r'Swapins:\s+(\d+)', vm), num(r'Swapouts:\s+(\d+)', vm), num(r'"Device Utilization %"=(\d+)', gpu),
        round(int(num(r'"In use system memory"=(\d+)', gpu) or 0) / 2**20)])
    if not found and now - (seen_at or start) > (8 if seen_at else max(baseline, 60)): break
else:
    print('watch.py: stopped after 60 minutes, the games may still be running')
