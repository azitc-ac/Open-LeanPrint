using System.Globalization;
using System.Resources;
using System.Windows.Markup;

namespace OpenLeanPrint.App.Localization;

/// <summary>
/// Every text the app shows, looked up in <c>Strings.resx</c> (English, the
/// fallback) and <c>Strings.&lt;language&gt;.resx</c>.
/// <para>
/// There is no language setting: .NET sets <see cref="CultureInfo.CurrentUICulture"/>
/// from the Windows display language, and a language without a file of its own
/// falls back to English.
/// </para>
/// </summary>
internal static class Strings
{
    internal static ResourceManager Resources { get; } =
        new("OpenLeanPrint.App.Localization.Strings", typeof(Strings).Assembly);

    /// <summary>The text for a key. A missing key shows itself instead of failing; the tests catch it.</summary>
    public static string Get(string key) => Resources.GetString(key, CultureInfo.CurrentUICulture) ?? $"[{key}]";

    /// <summary>The text for a key with its placeholders filled in.</summary>
    public static string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    /// <summary>
    /// The form that fits a number: <c>key_One</c> or <c>key_Other</c>. The
    /// number is placeholder {0}, anything else follows.
    /// </summary>
    public static string Count(string key, int count, params object?[] more) =>
        Format(count == 1 ? key + "_One" : key + "_Other", new object?[] { count }.Concat(more).ToArray());
}

/// <summary><c>{l:Loc Key}</c> in XAML.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider) => Strings.Get(Key);
}
