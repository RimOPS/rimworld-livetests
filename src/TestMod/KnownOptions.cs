#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;

namespace LiveTests;

/// <summary>
/// Which options of a request an action knows: those whose name is a text in the action's own code, or in code of the same
/// assembly that it leads to. Read from the code and not noted while the action runs, as an action reads some options only
/// in some situations, and some only later. Without RimWorld types, so the runner's tests compile this file too and test
/// it outside the game.
/// </summary>
/// <param name="assembly">The test mod.</param>
/// <param name="fail">
/// Takes the one message that some code can't be read. Every option then counts as known, as that code may read it. Code
/// that needs a mod which this game didn't load is left out without a message: it can't run in this game either.
/// </param>
internal sealed class KnownOptions(Assembly assembly, Action<string> fail)
{
    private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public
        | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    // What the code of one method names, all of it in this assembly. Methods and fields go by their token, as a generic
    // one is another object for each type it is used with.
    private sealed class Code
    {
        public readonly HashSet<string> Texts = [];
        public readonly HashSet<int> Methods = [], Uses = [], Writes = [];
        public readonly HashSet<Type> Makes = [];
    }

    private readonly Module module = assembly.ManifestModule;
    private readonly Dictionary<int, Code> codes = [];
    private readonly Dictionary<int, FieldInfo> fields = [];

    // The fields that can keep a request.
    private readonly HashSet<int> keepers = [];

    // The methods that use a field. A property's field is used by whoever calls the property.
    private readonly Dictionary<int, HashSet<int>> users = [];
    private bool read, readable = true;

    /// <summary>
    /// The options of <paramref name="request"/> that <paramref name="action"/> doesn't know. Only its own names count, not
    /// those of objects inside it.
    /// </summary>
    public List<string> Unknown(MethodBase action, JsonElement request)
    {
        if (request.ValueKind != JsonValueKind.Object) return [];
        var options = request.EnumerateObject().ToList();
        if (options.Count == 0) return [];
        ReadAssembly();
        if (!readable) return [];
        var known = Of(action, options.Select(o => o.Name)
            .Concat(options.Where(o => o.Value.ValueKind == JsonValueKind.String).Select(o => o.Value.GetString()!)).ToHashSet());
        return options.Select(o => o.Name).Where(n => !known.Contains(n)).ToList();
    }

    // Everything the action's code names, for a request with these names and texts.
    private HashSet<string> Of(MethodBase action, HashSet<string> asked)
    {
        var known = new HashSet<string>();
        var seen = new HashSet<int>();
        var left = new Stack<int>();
        void Follow(IEnumerable<int> methods)
        {
            foreach (var method in methods)
                if (seen.Add(method)) left.Push(method);
        }

        if (action.Module == module) Follow([action.MetadataToken]);
        while (left.Count > 0)
        {
            if (!codes.TryGetValue(left.Pop(), out var code)) continue;
            known.UnionWith(code.Texts);
            Follow(code.Methods);
            // A closure, an iterator or any other object does its work in its own methods, whoever calls them.
            foreach (var type in code.Makes) Follow(MethodsOf(type).Select(m => m.MetadataToken));
            // What an action leaves in a static field is for code that runs later, such as a patch.
            foreach (var field in code.Writes)
                if (fields[field].IsStatic) Follow(users[field]);
            foreach (var field in code.Uses)
            {
                if (keepers.Contains(field)) Follow(users[field]);
                Follow(InModule(Unnamed(fields[field])));
                if (Registered(fields[field]) is not { } registered) continue;
                // Registered under a name, such as the conditions of a wait. One that the request names is used. If it names
                // none, the action may use any.
                var named = registered.Where(r => asked.Contains(r.Key)).ToList();
                known.UnionWith(named.Select(r => r.Key));
                Follow(InModule((named.Count > 0 ? named : registered).Select(r => r.Value)));
            }
        }
        return known;
    }

    private IEnumerable<int> InModule(IEnumerable<Delegate> delegates) =>
        delegates.SelectMany(d => d.GetInvocationList()).Where(d => d.Method.Module == module).Select(d => d.Method.MetadataToken);

    // The delegates a static field has now without a name for each: one that a module sets, or a list that modules add to.
    private static IEnumerable<Delegate> Unnamed(FieldInfo field)
    {
        if (!field.IsStatic || field.DeclaringType!.ContainsGenericParameters) return [];
        if (typeof(Delegate).IsAssignableFrom(field.FieldType)) return field.GetValue(null) is Delegate one ? [one] : [];
        return typeof(IEnumerable<Delegate>).IsAssignableFrom(field.FieldType) && field.GetValue(null) is IEnumerable<Delegate> all ? all.ToList() : [];
    }

    // The entries of a static dictionary of delegates by name; null for any other field.
    private static List<KeyValuePair<string, Delegate>>? Registered(FieldInfo field)
    {
        if (!field.IsStatic || field.DeclaringType!.ContainsGenericParameters || !field.FieldType.IsGenericType
            || !typeof(IDictionary).IsAssignableFrom(field.FieldType)
            || field.FieldType.GetGenericArguments() is not [var key, var value] || key != typeof(string)
            || !typeof(Delegate).IsAssignableFrom(value) || field.GetValue(null) is not IDictionary entries) return null;
        return entries.Keys.Cast<string>().Where(name => entries[name] != null)
            .Select(name => KeyValuePair.Create(name, (Delegate)entries[name]!)).ToList();
    }

    // Whether a field of this type can keep a value of "wanted": itself, as in a queue or a tuple, or in its own fields.
    private bool Holds(Type type, Type wanted, int depth)
    {
        if (type == wanted) return true;
        // A delegate only takes or returns one.
        if (depth == 0 || typeof(Delegate).IsAssignableFrom(type)) return false;
        if (type.HasElementType) return Holds(type.GetElementType()!, wanted, depth);
        return type.IsGenericType && type.GetGenericArguments().Any(a => Holds(a, wanted, depth - 1))
            || type.Module == module && type.GetFields(Declared).Any(f => !f.IsStatic && Holds(f.FieldType, wanted, depth - 1));
    }

    // Without the static constructor. It has run before any request, and as it sets every static field it would lead from one
    // action to all.
    private static IEnumerable<MethodBase> MethodsOf(Type type) =>
        type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared).Where(c => !c.IsStatic));

    private void ReadAssembly()
    {
        if (read) return;
        read = true;
        var methods = new List<MethodBase>();
        MethodBase? reading = null;
        try
        {
            methods.AddRange(assembly.GetTypes().SelectMany(MethodsOf));
            var loaded = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name).ToHashSet();
            var notLoaded = assembly.GetReferencedAssemblies().Where(a => !loaded.Contains(a.Name)).Select(a => a.FullName).ToList();
            foreach (var method in methods)
                try
                {
                    codes[method.MetadataToken] = Read(reading = method);
                }
                // In a game the runtime misses the type, in the unit tests the file. Both messages name the assembly.
                catch (Exception e) when (e is TypeLoadException or FileNotFoundException && notLoaded.Any(e.Message.Contains))
                {
                }
        }
        catch (Exception e)
        {
            readable = false;
            fail($"Unknown options are not noticed, as the code of {(reading == null ? "the test mod" : $"{reading.DeclaringType?.Name}.{reading.Name}")} can't be read: {e.Message}");
            return;
        }
        foreach (var (method, code) in codes)
            foreach (var field in code.Uses)
                (users.TryGetValue(field, out var known) ? known : users[field] = []).Add(method);
        var getters = methods.Where(m => m.IsSpecialName && m.Name.StartsWith("get_", StringComparison.Ordinal))
            .Select(m => m.MetadataToken).ToHashSet();
        foreach (var (method, code) in codes)
            foreach (var getter in code.Methods.Where(m => getters.Contains(m) && codes.ContainsKey(m)))
                foreach (var field in codes[getter].Uses) users[field].Add(method);
    }

    private Code Read(MethodBase method)
    {
        var code = new Code();
        if (method.GetMethodBody() == null) return code;
        // An iterator or an async method only starts its state machine.
        if (method.GetCustomAttribute<StateMachineAttribute>() is { } machine) code.Makes.Add(Open(machine.StateMachineType));
        // The generator is only for the labels. Harmony's own takes the method's signature, which fails for a generic one.
        var labels = new DynamicMethod("labels", typeof(void), []).GetILGenerator();
        foreach (var (opcode, operand) in PatchProcessor.ReadMethodBody(method, labels))
            switch (operand)
            {
                case string text:
                    code.Texts.Add(text);
                    break;
                case MethodBase called when called.Module == module:
                    code.Methods.Add(called.MetadataToken);
                    if (opcode == OpCodes.Newobj) code.Makes.Add(Open(called.DeclaringType!));
                    break;
                case FieldInfo field when field.Module == module:
                    // Here, as the type can be of a mod that isn't loaded, and each time, as a generic field has many types.
                    if (Holds(field.FieldType, typeof(JsonElement), 3)) keepers.Add(field.MetadataToken);
                    fields[field.MetadataToken] = field;
                    code.Uses.Add(field.MetadataToken);
                    if (opcode == OpCodes.Stsfld || opcode == OpCodes.Stfld) code.Writes.Add(field.MetadataToken);
                    break;
            }
        return code;
    }

    private static Type Open(Type type) => type.IsGenericType ? type.GetGenericTypeDefinition() : type;
}
