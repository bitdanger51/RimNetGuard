using System.Globalization;

namespace ModGuard;

public static class Lang
{
    public const int Zh = 0, En = 1, Ru = 2, Ja = 3;
    public static int Current = FromCulture();

    public static string T(string zh, string en, string ru, string ja) =>
        Current switch { Zh => zh, Ru => ru, Ja => ja, _ => en };

    public static int FromCulture() => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch { "zh" => Zh, "ru" => Ru, "ja" => Ja, _ => En };
}
