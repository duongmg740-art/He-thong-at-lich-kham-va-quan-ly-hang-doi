using ClinicQueue.Api.Services;

namespace ClinicQueue.Api.Tests;

public sealed class PhoneNumberValidatorTests
{
    [Theory]
    [InlineData("0900000000", "0900000000")]
    [InlineData("+84912345678", "0912345678")]
    [InlineData("0912 345 678", "0912345678")]
    [InlineData("(090) 123-4567", "0901234567")]
    public void TryNormalize_accepts_valid_number_formats(string input, string expected)
    {
        var valid = PhoneNumberValidator.TryNormalize(input, out var normalized);

        Assert.True(valid);
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("091234567")]
    [InlineData("09123456789")]
    [InlineData("abcdefghij")]
    [InlineData("09000/00000")]
    [InlineData("+84123456789")]
    public void TryNormalize_rejects_invalid_number_formats(string? input)
    {
        var valid = PhoneNumberValidator.TryNormalize(input, out var normalized);

        Assert.False(valid);
        Assert.Empty(normalized);
    }
}
