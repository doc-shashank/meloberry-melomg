using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;
using Melomg.Application;
using Melomg.Cli.Commands;
using Melomg.Domain.Documents;
using Melomg.Domain.Kernel;
using Melomg.Infrastructure;
using Melomg.Infrastructure.Kernel;
using Xunit;

namespace Melomg.ArchitectureTests;

public sealed class CleanCliDependencyRuleTests
{
    private static readonly OpCode[] SingleByteOpCodes = new OpCode[256];
    private static readonly OpCode[] TwoByteOpCodes = new OpCode[256];

    static CleanCliDependencyRuleTests()
    {
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode opCode)
                continue;

            ushort value = (ushort)opCode.Value;
            if (value < 0x100)
                SingleByteOpCodes[value] = opCode;
            else if ((value >> 8) == 0xFE)
                TwoByteOpCodes[value & 0xFF] = opCode;
        }
    }

    [Fact]
    public void Domain_DependsOnNoOtherLayerOrThirdPartyPackages()
    {
        var domainAssembly = typeof(Result).Assembly;
        var referencedNames = domainAssembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();

        Assert.DoesNotContain(referencedNames, n =>
            n.StartsWith("Melomg.Application", StringComparison.Ordinal) ||
            n.StartsWith("Melomg.Infrastructure", StringComparison.Ordinal) ||
            n.StartsWith("melomg", StringComparison.Ordinal) ||
            n.StartsWith("Microsoft.Data.Sqlite", StringComparison.Ordinal) ||
            n.StartsWith("Microsoft.Extensions", StringComparison.Ordinal) ||
            n.StartsWith("Microsoft.ML.OnnxRuntime", StringComparison.Ordinal) ||
            n.StartsWith("Microsoft.Windows.SDK", StringComparison.Ordinal) ||
            n.StartsWith("WinRT.Runtime", StringComparison.Ordinal));

        AssertNoConsoleUsage(domainAssembly);
    }

    [Fact]
    public void Application_DoesNotDependOnInfrastructureOrCliOrSqliteOrConsole()
    {
        var appAssembly = typeof(Melomg.Application.DependencyInjection).Assembly;
        var referencedNames = appAssembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();

        Assert.DoesNotContain(referencedNames, n =>
            n.StartsWith("Melomg.Infrastructure", StringComparison.Ordinal) ||
            n.StartsWith("melomg", StringComparison.Ordinal) ||
            n.StartsWith("Microsoft.Data.Sqlite", StringComparison.Ordinal) ||
            n.StartsWith("Microsoft.ML.OnnxRuntime", StringComparison.Ordinal) ||
            n.StartsWith("Microsoft.Windows.SDK", StringComparison.Ordinal) ||
            n.StartsWith("WinRT.Runtime", StringComparison.Ordinal));

        AssertNoConsoleUsage(appAssembly);
    }

    [Fact]
    public void Application_HasNoDirectFileSystemOrEnvironmentCalls()
    {
        var appAssembly = typeof(Melomg.Application.DependencyInjection).Assembly;
        var violations = new List<string>();

        foreach (var type in appAssembly.GetTypes())
        {
            foreach (var member in GetExecutableMembers(type))
            {
                foreach (var referenced in EnumerateIlReferencedMembers(member))
                {
                    var decl = referenced.DeclaringType;
                    if (decl == typeof(File) ||
                        decl == typeof(Directory) ||
                        decl == typeof(FileInfo) ||
                        decl == typeof(DirectoryInfo))
                    {
                        violations.Add($"{type.FullName}.{member.Name} directly calls {decl.Name}.{referenced.Name}");
                    }

                    if (decl == typeof(Environment) &&
                        string.Equals(referenced.Name, nameof(Environment.GetEnvironmentVariable), StringComparison.Ordinal))
                    {
                        violations.Add($"{type.FullName}.{member.Name} calls Environment.GetEnvironmentVariable");
                    }
                }
            }
        }

        Assert.True(violations.Count == 0,
            "Melomg.Application must not perform direct filesystem I/O or read environment variables:\n" +
            string.Join('\n', violations));
    }

    [Fact]
    public void CliCommands_DoNotDependOnInfrastructureOrSqliteOrSystemConsoleDirectly()
    {
        var cliAssembly = typeof(IngestCliCommand).Assembly;
        var commandTypes = cliAssembly.GetTypes()
            .Where(IsInCliCommandsNamespace)
            .ToList();

        Assert.NotEmpty(commandTypes);

        foreach (var type in commandTypes)
        {
            foreach (var ctor in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                foreach (var param in ctor.GetParameters())
                {
                    Assert.False(IsForbiddenInfraType(param.ParameterType),
                        $"CLI Command '{type.FullName}' injects forbidden type '{param.ParameterType.FullName}'.");
                }
            }

            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            {
                Assert.False(IsForbiddenInfraType(field.FieldType),
                    $"CLI Command '{type.FullName}' holds forbidden field '{field.FieldType.FullName}'.");
            }

            foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            {
                Assert.False(IsForbiddenInfraType(prop.PropertyType),
                    $"CLI Command '{type.FullName}' exposes forbidden property '{prop.PropertyType.FullName}'.");
            }

            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                Assert.False(IsForbiddenInfraType(method.ReturnType),
                    $"CLI Command '{type.FullName}.{method.Name}' returns forbidden type.");
            }

            AssertTypeHasNoConsoleCalls(type);
        }
    }

    [Fact]
    public void CliOutsideHosting_DoesNotReferenceInfrastructure()
    {
        var cliAssembly = typeof(IngestCliCommand).Assembly;
        var infraAssembly = typeof(MelomgStorageOptions).Assembly;
        var violations = new List<string>();

        foreach (var type in cliAssembly.GetTypes())
        {
            var effectiveNs = GetRootDeclaringType(type).Namespace;
            if (string.Equals(effectiveNs, "Melomg.Cli.Hosting", StringComparison.Ordinal) ||
                effectiveNs?.StartsWith("Melomg.Cli.Hosting.", StringComparison.Ordinal) == true)
            {
                continue;
            }

            if (string.Equals(type.Name, "Program", StringComparison.Ordinal))
                continue;

            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

            foreach (var field in type.GetFields(flags))
            {
                if (ReferencesAssembly(field.FieldType, infraAssembly))
                    violations.Add($"{type.FullName}.{field.Name} field references {field.FieldType.FullName}");
            }

            foreach (var prop in type.GetProperties(flags))
            {
                if (ReferencesAssembly(prop.PropertyType, infraAssembly))
                    violations.Add($"{type.FullName}.{prop.Name} property references {prop.PropertyType.FullName}");
            }

            foreach (var member in GetExecutableMembers(type))
            {
                foreach (var param in member.GetParameters())
                {
                    if (ReferencesAssembly(param.ParameterType, infraAssembly))
                        violations.Add($"{type.FullName}.{member.Name} param '{param.Name}' references {param.ParameterType.FullName}");
                }

                if (member is MethodInfo mi && ReferencesAssembly(mi.ReturnType, infraAssembly))
                    violations.Add($"{type.FullName}.{member.Name} return type references {mi.ReturnType.FullName}");

                foreach (var referenced in EnumerateIlReferencedMembers(member))
                {
                    if (referenced.DeclaringType is not null && ReferencesAssembly(referenced.DeclaringType, infraAssembly))
                        violations.Add($"{type.FullName}.{member.Name} IL references {referenced.DeclaringType.FullName}.{referenced.Name}");
                }

                foreach (var referencedType in EnumerateIlReferencedTypes(member))
                {
                    if (ReferencesAssembly(referencedType, infraAssembly))
                        violations.Add($"{type.FullName}.{member.Name} IL references type {referencedType.FullName}");
                }
            }
        }

        Assert.True(violations.Count == 0,
            "No type in Melomg.Cli outside Melomg.Cli.Hosting may reference Melomg.Infrastructure:\n" +
            string.Join('\n', violations));
    }

    [Fact]
    public void DomainEntities_HaveNoPublicConstructorsAndNoPublicPropertySetters()
    {
        var domainAssembly = typeof(Result).Assembly;
        var entityTypes = domainAssembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && t.IsSealed &&
                        (t.Namespace?.StartsWith("Melomg.Domain.Documents", StringComparison.Ordinal) == true ||
                         t.Namespace?.StartsWith("Melomg.Domain.Models", StringComparison.Ordinal) == true ||
                         t.Namespace?.StartsWith("Melomg.Domain.Configuration", StringComparison.Ordinal) == true))
            .Where(t => !t.IsNested && !typeof(Delegate).IsAssignableFrom(t))
            .Where(t => !t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEquatable<>)))
            .ToList();

        Assert.True(entityTypes.Count >= 4, $"Expected at least 4 domain entity classes, found {entityTypes.Count}.");
        Assert.Contains(entityTypes, t => t.Name == "PdfDocument");
        Assert.Contains(entityTypes, t => t.Name == "DocumentFigure");
        Assert.Contains(entityTypes, t => t.Name == "OnnxModelProfile");
        Assert.Contains(entityTypes, t => t.Name == "MelomgDefaultsProfile");

        foreach (var entity in entityTypes)
        {
            var publicCtors = entity.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            Assert.True(publicCtors.Length == 0, $"Entity '{entity.FullName}' must not expose public constructors.");

            foreach (var prop in entity.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (prop.SetMethod is not null)
                {
                    Assert.False(prop.SetMethod.IsPublic,
                        $"Entity property '{entity.FullName}.{prop.Name}' must not have a public setter.");
                }
            }
        }
    }

    private static readonly HashSet<string> VerticalDomains = new(StringComparer.Ordinal)
    {
        "Kernel",
        "Documents",
        "Models",
        "PdfAnalysis",
        "Extraction",
        "Configuration"
    };

    private static readonly Dictionary<string, HashSet<string>> AllowedDomainDependencies = new(StringComparer.Ordinal)
    {
        ["Kernel"] = ["Kernel"],
        ["Documents"] = ["Kernel", "Documents"],
        ["Models"] = ["Kernel", "Documents", "Models"],
        ["PdfAnalysis"] = ["Kernel", "Documents", "Models", "PdfAnalysis"],
        ["Extraction"] = ["Kernel", "Documents", "Models", "PdfAnalysis", "Extraction"],
        ["Configuration"] = ["Kernel", "Documents", "Models", "Extraction", "Configuration"]
    };

    [Fact]
    public void VerticalDomainIsolation_CoreLayersRespectAllowedDomainDependencies()
    {
        Assembly[] coreAssemblies =
        [
            typeof(Result).Assembly,
            typeof(Melomg.Application.DependencyInjection).Assembly,
            typeof(MelomgStorageOptions).Assembly
        ];

        var coreAssemblySet = coreAssemblies.ToHashSet();
        var observedDisallowedEdges = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var assembly in coreAssemblies)
        {
            foreach (var type in assembly.GetTypes())
            {
                var rootType = GetRootDeclaringType(type);
                var sourceDomain = TryGetVerticalDomain(rootType.Namespace);
                if (sourceDomain is null || string.Equals(sourceDomain, "Orchestration", StringComparison.Ordinal))
                    continue;

                var allowedTargets = AllowedDomainDependencies[sourceDomain];
                var referencedTypes = CollectReferencedCoreTypes(type, coreAssemblySet);

                foreach (var targetType in referencedTypes)
                {
                    var targetRoot = GetRootDeclaringType(targetType);
                    var targetDomain = TryGetVerticalDomain(targetRoot.Namespace);
                    if (targetDomain is null || allowedTargets.Contains(targetDomain))
                        continue;

                    observedDisallowedEdges.Add($"{rootType.FullName} -> {targetDomain}");
                }
            }
        }

        Assert.True(observedDisallowedEdges.Count == 0,
            "Vertical domain isolation violation(s) detected:\n" +
            string.Join('\n', observedDisallowedEdges));
    }

    [Fact]
    public void Domain_OnlySupportsVisualImageAndDiagramCategories()
    {
        var names = Enum.GetNames<FigureCategory>();
        Assert.Equal(["Figure", "Diagram", "Chart"], names);
        Assert.DoesNotContain("Table", names);
        Assert.DoesNotContain("Formula", names);
        Assert.DoesNotContain("Equation", names);
        Assert.DoesNotContain("Box", names);
    }

    [Fact]
    public void AllMelomgAssemblies_ShareUnifiedProjectVersion()
    {
        var domainAsm = typeof(Result).Assembly;
        var appAsm = typeof(Melomg.Application.DependencyInjection).Assembly;
        var infraAsm = typeof(MelomgStorageOptions).Assembly;
        var cliAsm = typeof(IngestCliCommand).Assembly;

        string expected = MelomgVersion.Resolve(domainAsm);
        Assert.False(string.IsNullOrWhiteSpace(expected));
        Assert.Matches(@"^\d+\.\d+\.\d+", expected);
        Assert.Equal(expected, MelomgVersion.Resolve(appAsm));
        Assert.Equal(expected, MelomgVersion.Resolve(infraAsm));
        Assert.Equal(expected, MelomgVersion.Resolve(cliAsm));
        Assert.Equal(expected, VersionCliCommand.GetCliVersion());

        var assemblyVersion = domainAsm.GetName().Version;
        Assert.NotNull(assemblyVersion);
        Assert.Equal(assemblyVersion, appAsm.GetName().Version);
        Assert.Equal(assemblyVersion, infraAsm.GetName().Version);
        Assert.Equal(assemblyVersion, cliAsm.GetName().Version);
    }

    private static Type GetRootDeclaringType(Type type)
    {
        var current = type;
        while (current.DeclaringType is not null)
            current = current.DeclaringType;
        return current;
    }

    private static string? TryGetVerticalDomain(string? ns)
    {
        if (string.IsNullOrWhiteSpace(ns))
            return null;

        var parts = ns.Split('.');
        if (parts.Length < 3 || !string.Equals(parts[0], "Melomg", StringComparison.Ordinal))
            return null;

        if (parts[1] is not ("Domain" or "Application" or "Infrastructure"))
            return null;

        var segment = parts[2];
        if (string.Equals(segment, "Orchestration", StringComparison.Ordinal))
            return "Orchestration";

        return VerticalDomains.Contains(segment) ? segment : null;
    }

    private static IEnumerable<Type> CollectReferencedCoreTypes(Type type, HashSet<Assembly> coreAssemblies)
    {
        var collected = new HashSet<Type>();

        void AddTypeRecursive(Type? t)
        {
            if (t is null) return;
            if (coreAssemblies.Contains(t.Assembly))
                collected.Add(t);
            if (t.IsGenericType)
            {
                foreach (var arg in t.GetGenericArguments())
                    AddTypeRecursive(arg);
            }
            if (t.HasElementType)
                AddTypeRecursive(t.GetElementType());
        }

        AddTypeRecursive(type.BaseType);
        foreach (var iface in type.GetInterfaces())
            AddTypeRecursive(iface);

        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        foreach (var field in type.GetFields(flags))
            AddTypeRecursive(field.FieldType);

        foreach (var prop in type.GetProperties(flags))
            AddTypeRecursive(prop.PropertyType);

        foreach (var member in GetExecutableMembers(type))
        {
            foreach (var param in member.GetParameters())
                AddTypeRecursive(param.ParameterType);

            if (member is MethodInfo mi)
                AddTypeRecursive(mi.ReturnType);

            foreach (var referenced in EnumerateIlReferencedMembers(member))
            {
                AddTypeRecursive(referenced.DeclaringType);
                if (referenced is FieldInfo fi)
                    AddTypeRecursive(fi.FieldType);
                else if (referenced is MethodInfo rmi)
                {
                    AddTypeRecursive(rmi.ReturnType);
                    foreach (var p in rmi.GetParameters())
                        AddTypeRecursive(p.ParameterType);
                }
            }

            foreach (var referencedType in EnumerateIlReferencedTypes(member))
                AddTypeRecursive(referencedType);
        }

        return collected;
    }

    private static bool ReferencesAssembly(Type type, Assembly targetAssembly)
    {
        if (type.Assembly == targetAssembly)
            return true;
        if (type.IsGenericType)
            return type.GetGenericArguments().Any(arg => ReferencesAssembly(arg, targetAssembly));
        if (type.HasElementType && type.GetElementType() is { } elem)
            return ReferencesAssembly(elem, targetAssembly);
        return false;
    }

    private static bool IsInCliCommandsNamespace(Type type)
    {
        for (Type? current = type; current is not null; current = current.DeclaringType)
        {
            if (string.Equals(current.Namespace, "Melomg.Cli.Commands", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool IsForbiddenInfraType(Type type) =>
        type.Assembly == typeof(MelomgStorageOptions).Assembly ||
        type.FullName?.StartsWith("Microsoft.Data.Sqlite", StringComparison.Ordinal) == true ||
        type.FullName?.StartsWith("Microsoft.ML.OnnxRuntime", StringComparison.Ordinal) == true ||
        type == typeof(Console);

    private static void AssertNoConsoleUsage(Assembly assembly)
    {
        foreach (var type in assembly.GetTypes())
            AssertTypeHasNoConsoleCalls(type);
    }

    private static void AssertTypeHasNoConsoleCalls(Type type)
    {
        const BindingFlags AllMembers =
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.DeclaredOnly;

        foreach (var field in type.GetFields(AllMembers))
        {
            Assert.False(field.FieldType == typeof(Console),
                $"Type '{type.FullName}' holds forbidden System.Console field '{field.Name}'.");
        }

        foreach (var prop in type.GetProperties(AllMembers))
        {
            Assert.False(prop.PropertyType == typeof(Console),
                $"Type '{type.FullName}' exposes forbidden System.Console property '{prop.Name}'.");
        }

        foreach (var member in GetExecutableMembers(type))
        {
            foreach (var referenced in EnumerateIlReferencedMembers(member))
            {
                if (referenced == typeof(Console) || referenced.DeclaringType == typeof(Console))
                {
                    Assert.Fail(
                        $"Type '{type.FullName}' method '{member.Name}' directly references forbidden System.Console member '{referenced.Name}'.");
                }
            }
        }
    }

    private static IEnumerable<MethodBase> GetExecutableMembers(Type type)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var ctor in type.GetConstructors(flags))
            yield return ctor;
        foreach (var method in type.GetMethods(flags))
            yield return method;
    }

    private static IEnumerable<MemberInfo> EnumerateIlReferencedMembers(MethodBase method)
    {
        MethodBody? body;
        try { body = method.GetMethodBody(); }
        catch { yield break; }

        byte[]? il = body?.GetILAsByteArray();
        if (il is null || il.Length == 0)
            yield break;

        Module module = method.Module;
        Type[]? genericTypeArgs = method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : null;
        Type[]? genericMethodArgs = method is MethodInfo { IsGenericMethod: true } mi ? mi.GetGenericArguments() : null;

        foreach (var (op, token) in WalkIlMetadataTokens(il))
        {
            if (op.OperandType is OperandType.InlineMethod or OperandType.InlineField or OperandType.InlineTok)
            {
                MemberInfo? member = null;
                try { member = module.ResolveMember(token, genericTypeArgs, genericMethodArgs); }
                catch { /* ignore unresolvable generic specs or non-member tokens */ }
                if (member is not null)
                    yield return member;
            }
        }
    }

    private static IEnumerable<Type> EnumerateIlReferencedTypes(MethodBase method)
    {
        MethodBody? body;
        try { body = method.GetMethodBody(); }
        catch { yield break; }

        byte[]? il = body?.GetILAsByteArray();
        if (il is null || il.Length == 0)
            yield break;

        Module module = method.Module;
        Type[]? genericTypeArgs = method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : null;
        Type[]? genericMethodArgs = method is MethodInfo { IsGenericMethod: true } mi ? mi.GetGenericArguments() : null;

        foreach (var (op, token) in WalkIlMetadataTokens(il))
        {
            if (op.OperandType is OperandType.InlineType or OperandType.InlineTok)
            {
                Type? resolved = null;
                try { resolved = module.ResolveType(token, genericTypeArgs, genericMethodArgs); }
                catch { /* ignore non-type tokens */ }
                if (resolved is not null)
                    yield return resolved;
            }
        }
    }

    private static IEnumerable<(OpCode Op, int Token)> WalkIlMetadataTokens(byte[] il)
    {
        int offset = 0;
        while (offset < il.Length)
        {
            OpCode opCode;
            byte code = il[offset++];
            if (code == 0xFE)
            {
                if (offset >= il.Length)
                    yield break;
                opCode = TwoByteOpCodes[il[offset++]];
            }
            else
            {
                opCode = SingleByteOpCodes[code];
            }

            switch (opCode.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    offset += 1;
                    break;
                case OperandType.InlineVar:
                    offset += 2;
                    break;
                case OperandType.InlineI:
                case OperandType.ShortInlineR:
                case OperandType.InlineBrTarget:
                case OperandType.InlineSig:
                case OperandType.InlineString:
                    offset += 4;
                    break;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    offset += 8;
                    break;
                case OperandType.InlineSwitch:
                    if (offset + 4 > il.Length)
                        yield break;
                    uint count = BinaryPrimitives.ReadUInt32LittleEndian(il.AsSpan(offset, 4));
                    offset += 4 + checked((int)count * 4);
                    break;
                case OperandType.InlineMethod:
                case OperandType.InlineField:
                case OperandType.InlineTok:
                case OperandType.InlineType:
                    if (offset + 4 > il.Length)
                        yield break;
                    int token = BinaryPrimitives.ReadInt32LittleEndian(il.AsSpan(offset, 4));
                    offset += 4;
                    yield return (opCode, token);
                    break;
            }
        }
    }
}
