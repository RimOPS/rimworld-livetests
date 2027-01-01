#!/usr/bin/env python3
"""summary.py <out folder of two-runs.sh>: memory and cores of run 1, run 2 and both, the lowest memory level, and each run's result and cases."""
import csv, os, re, sys

out = sys.argv[1]
number = lambda row, key: float(row[key] or 0)
def middle(values): values = sorted(values); return values[len(values) // 2] if values else 0

rows = list(csv.DictReader(open(os.path.join(out, 'usage.csv')))); games = [r for r in rows if r['phase'] == 'games']
if games:
    memory = lambda r, run: number(r, run + 'host_mb') + number(r, run + 'client_mb')
    cores = lambda r, run: (number(r, run + 'host_cpu') + number(r, run + 'client_cpu')) / 100
    for name, runs in (('run 1', '1'), ('run 2', '2'), ('both', '12')):
        print(f"{name}: highest memory {max(sum(memory(r, x) for x in runs) for r in games) / 1024:.1f} GB, "
              f"usual cores {middle([sum(cores(r, x) for x in runs) for r in games if any(cores(r, x) for x in runs)]):.1f}")
    print(f"the Mac: memory level {rows[0]['free_pct']}% before, {min(int(r['free_pct']) for r in games)}% lowest, "
          f"processor {middle([number(r, 'cpu_all') for r in games]):.0f}% usual, "
          f"swap +{max(number(r, 'swap_mb') for r in games) - number(rows[0], 'swap_mb'):.0f} MB")
else:
    print('no game was seen')
for run in '12':
    log = os.path.join(out, f'run{run}.log')
    if not os.path.exists(log): continue
    text = open(log, errors='replace').read()
    others = [f'{c} {r}' for c, r in re.findall(r'\] (\S+) (PASS|FAIL|BLOCKED)', text) if r != 'PASS']
    print(f"run {run}: {(re.findall('Result: (.*)', text) or ['no result, see ' + log])[-1]}; not passed: {', '.join(others) or 'none'}")
