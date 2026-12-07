using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;
using Melomg.Application;
using Melomg.Cli.Commands;
using Melomg.Domain.Common;
using Melomg.Domain.Documents;
using Melomg.Infrastructure;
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
    public void DomainEntities_HaveNoPublicConstructorsAndNoPublicPropertySetters()
    {
        var domainAssembly = typeof(Result).Assembly;
        var entityTypes = domainAssembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && t.IsSealed &&
                        (t.Namespace?.StartsWith("Melomg.Domain.Documents", StringComparison.Ordinal) == true ||
                         t.Namespace?.StartsWith("Melomg.Domain.Models", StringComparison.Ordinal) == true))
            .Where(t => !t.IsNested && !typeof(Delegate).IsAssignableFrom(t))
            .Where(t => !t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEquatable<>)))
            .ToList();

        Assert.True(entityTypes.Count >= 3, $"Expected at least 3 domain entity classes, found {entityTypes.Count}.");
        Assert.Contains(entityTypes, t => t.Name == "PdfDocument");
        Assert.Contains(entityTypes, t => t.Name == "DocumentFigure");
        Assert.Contains(entityTypes, t => t.Name == "OnnxModelProfile");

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
        {
            AssertTypeHasNoConsoleCalls(type);
        }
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

        foreach (var ctor in type.GetConstructors(AllMembers))
        {
            AssertMethodHasNoConsoleCalls(type, ctor);
        }

        foreach (var method in type.GetMethods(AllMembers))
        {
            AssertMethodHasNoConsoleCalls(type, method);
        }
    }

    private static void AssertMethodHasNoConsoleCalls(Type declaringType, MethodBase method)
    {
        MethodBody? body;
        try
        {
            body = method.GetMethodBody();
        }
        catch
        {
            return;
        }

        byte[]? il = body?.GetILAsByteArray();
        if (il is null || il.Length == 0)
            return;

        Module module = declaringType.Module;
        Type[]? genericTypeArgs = declaringType.IsGenericType ? declaringType.GetGenericArguments() : null;
        Type[]? genericMethodArgs = method is MethodInfo { IsGenericMethod: true } mi ? mi.GetGenericArguments() : null;

        int offset = 0;
        while (offset < il.Length)
        {
            OpCode opCode;
            byte code = il[offset++];
            if (code == 0xFE)
            {
                if (offset >= il.Length)
                    break;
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

                case OperandType.InlineMethod:
                case OperandType.InlineField:
                case OperandType.InlineTok:
                case OperandType.InlineType:
                {
                    if (offset + 4 > il.Length)
                        return;

                    int metadataToken = BinaryPrimitives.ReadInt32LittleEndian(il.AsSpan(offset, 4));
                    offset += 4;

                    MemberInfo? member = null;
                    try
                    {
                        member = module.ResolveMember(metadataToken, genericTypeArgs, genericMethodArgs);
                    }
                    catch
                    {
                        // Ignore unresolvable generic specs or non-member tokens
                    }

                    if (member == typeof(Console) || member?.DeclaringType == typeof(Console))
                    {
                        Assert.Fail(
                            $"Type '{declaringType.FullName}' method '{method.Name}' directly references forbidden System.Console member '{member?.Name ?? "Console"}'.");
                    }
                    break;
                }

                case OperandType.InlineI8:
                case OperandType.InlineR:
                    offset += 8;
                    break;

                case OperandType.InlineSwitch:
                {
                    if (offset + 4 > il.Length)
                        return;
                    uint count = BinaryPrimitives.ReadUInt32LittleEndian(il.AsSpan(offset, 4));
                    offset += 4 + checked((int)count * 4);
                    break;
                }
            }
        }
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
}
