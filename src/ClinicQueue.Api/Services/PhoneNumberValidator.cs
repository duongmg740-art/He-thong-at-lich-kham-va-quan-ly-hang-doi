using System.Text.RegularExpressions;

namespace ClinicQueue.Api.Services;

public static partial class PhoneNumberValidator
{
    [GeneratedRegex(@"^(?:0[235789]\d{8}|\+84[235789]\d{8})$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidVietnameseNumber();

    public static bool TryNormalize(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var compact = Regex.Replace(value.Trim(), @"[\s().-]", string.Empty);
        if (!ValidVietnameseNumber().IsMatch(compact))
        {
            return false;
        }

        normalized = compact.StartsWith("+84", StringComparison.Ordinal)
            ? $"0{compact[3..]}"
            : compact;
        return true;
    }
}
