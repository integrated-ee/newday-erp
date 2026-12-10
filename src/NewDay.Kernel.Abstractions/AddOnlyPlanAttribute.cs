namespace NewDay.Kernel;

/// <summary>
/// Marks a command that runs only as the first step of an add-only plan (<see cref="CommandPlan.AddOnly"/>; spec
/// docs/specs/auto-pack-updates.md section 5). The kernel refuses it anywhere else
/// (<see cref="KernelErrorCodes.AddOnlyPlanRequired"/>), and refuses an add-only plan that starts with any other command
/// (<see cref="KernelErrorCodes.AddOnlyPlanInvalid"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AddOnlyPlanAttribute : Attribute
{
    /// <summary>True when <paramref name="commandType"/> is marked.</summary>
    /// <param name="commandType">The command type.</param>
    public static bool IsOn(Type commandType)
    {
        ArgumentNullException.ThrowIfNull(commandType);
        return Attribute.IsDefined(commandType, typeof(AddOnlyPlanAttribute), inherit: false);
    }
}
