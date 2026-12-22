using System.Reflection;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Issue #813, the declaration itself: <c>[RequiresSignedInPerson(Code, Rule)]</c> in Kernel.Abstractions next to
/// <c>[RequiresRecentSignIn]</c>; a command keeps its existing error code and rule; the kernel's default is
/// <c>kernel.signed-in-person-required</c>; a follow-up is refused <c>kernel.person-only-in-follow-up</c>. The codes are
/// stable and have their texts in English and Estonian.
/// </summary>
public sealed class RequiresSignedInPersonAttributeTests
{
    [Fact]
    public void Declared_without_arguments_it_refuses_with_the_kernels_default_code_and_rule()
    {
        var attribute = new RequiresSignedInPersonAttribute();

        Assert.Equal(("kernel.signed-in-person-required", "signed-in-person"), (attribute.Code, attribute.Rule));
        Assert.Equal(KernelErrorCodes.SignedInPersonRequired, attribute.Code);
        Assert.Equal(RequiresSignedInPersonAttribute.DefaultRule, attribute.Rule);
    }

    [Fact]
    public void Declared_with_a_code_and_rule_it_keeps_them()
    {
        var attribute = new RequiresSignedInPersonAttribute("vat.person-required", "file-by-person");

        Assert.Equal(("vat.person-required", "file-by-person"), (attribute.Code, attribute.Rule));
    }

    [Fact]
    public void It_is_declared_once_on_a_command_record_and_not_inherited()
    {
        var usage = typeof(RequiresSignedInPersonAttribute).GetCustomAttribute<AttributeUsageAttribute>()!;

        Assert.Equal((AttributeTargets.Class, false, false), (usage.ValidOn, usage.Inherited, usage.AllowMultiple));
        Assert.Equal(typeof(RequiresRecentSignInAttribute).Namespace, typeof(RequiresSignedInPersonAttribute).Namespace);
        Assert.Equal(typeof(RequiresRecentSignInAttribute).Assembly, typeof(RequiresSignedInPersonAttribute).Assembly);
    }

    [Theory]
    [InlineData(nameof(KernelErrorCodes.SignedInPersonRequired), "kernel.signed-in-person-required")]
    [InlineData(nameof(KernelErrorCodes.PersonOnlyInFollowUp), "kernel.person-only-in-follow-up")]
    public void The_kernels_codes_are_stable_and_have_english_and_estonian_texts(string constant, string code)
    {
        var field = typeof(KernelErrorCodes).GetField(constant, BindingFlags.Public | BindingFlags.Static)!;

        Assert.Equal(code, (string)field.GetRawConstantValue()!);
        var texts = field.GetCustomAttributes<TextAttribute>().ToDictionary(t => t.Language, t => t.Text, StringComparer.Ordinal);
        Assert.Equal(["en", "et"], texts.Keys.Order(StringComparer.Ordinal));
        Assert.All(texts.Values, t => Assert.False(string.IsNullOrWhiteSpace(t)));
    }
}
