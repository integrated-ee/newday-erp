using System.Reflection;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Spec docs/specs/inventory.md erratum #945, HS3: which provider slots belong to the host, and which modules are the host's. Both lists are
/// decisions: a new slot about who a person is or what they may do belongs in the first one.
/// </summary>
public sealed class HostSlotTests
{
    [Fact]
    public void The_slots_only_the_host_fills_are_these() => Assert.Equal(["company.member"], HostSlots.Names);

    [Fact]
    public void Only_the_hosts_identity_module_is_marked_as_the_hosts()
    {
        var marked = Directory.GetFiles(AppContext.BaseDirectory, "NewDay.*.dll")
            .Where(f => !f.EndsWith("Tests.dll", StringComparison.Ordinal))
            .SelectMany(f => Assembly.Load(AssemblyName.GetAssemblyName(f)).GetTypes())
            .Where(t => t != typeof(IHostModule) && typeof(IHostModule).IsAssignableFrom(t));

        Assert.Equal([typeof(IdentityModule)], marked);
    }

    [Fact]
    public void Every_slot_the_hosts_module_fills_is_closed_for_the_others()
    {
        var builder = DispatchProxy.Create<IModuleBuilder, SlotRecorder>();
        new IdentityModule().Register(builder);

        Assert.Equal(HostSlots.Names, ((SlotRecorder)(object)builder).Slots.Order(StringComparer.Ordinal));
    }

    /// <summary>A builder that notes the slots a module fills and takes everything else.</summary>
    public class SlotRecorder : DispatchProxy
    {
        internal HashSet<string> Slots { get; } = new(StringComparer.Ordinal);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            foreach (var slot in args?.Where(a => a?.GetType() is { IsGenericType: true } t && t.GetGenericTypeDefinition() == typeof(ProviderSlot<,>)) ?? [])
            {
                Slots.Add((string)slot!.GetType().GetProperty("Name")!.GetValue(slot)!);
            }

            return targetMethod!.ReturnType == typeof(IModuleBuilder) ? this
                : targetMethod.ReturnType == typeof(string) ? IdentityModule.ModuleName
                : null;
        }
    }
}
