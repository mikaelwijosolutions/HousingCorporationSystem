using System.Globalization;

namespace Fjallsatern.Core.Services;

public enum Gender { Unknown = 0, Male = 1, Female = 2 }

/// <summary>
/// Birth date, age and gender read from a Swedish personnummer (or samordningsnummer).
/// Works on the decrypted value; callers must not show or store the number itself.
/// </summary>
public static class PersonalNumberInfo
{
    /// <summary>
    /// The birth date, or null when the value is not a valid personnummer (e.g. an organisationsnummer).
    /// Accepts YYMMDD-NNNN, YYMMDD+NNNN (100 years or older), YYYYMMDD-NNNN and the same without separator.
    /// A 10-digit number without '+' is taken as the latest century that puts the birth date on or before
    /// <paramref name="today"/>. Samordningsnummer (day + 60) are handled.
    /// </summary>
    public static DateOnly? BirthDate(string? value, DateOnly today)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
        int year;
        string mmdd;
        if (digits.Length == 12)
        {
            year = int.Parse(digits[..4], CultureInfo.InvariantCulture);
            mmdd = digits[4..8];
        }
        else if (digits.Length == 10)
        {
            var yy = int.Parse(digits[..2], CultureInfo.InvariantCulture);
            mmdd = digits[2..6];
            year = today.Year / 100 * 100 + yy;
            if (year > today.Year) year -= 100;
            if (value.Contains('+')) year -= 100;
        }
        else return null;

        var month = int.Parse(mmdd[..2], CultureInfo.InvariantCulture);
        var day = int.Parse(mmdd[2..], CultureInfo.InvariantCulture);
        if (day > 60) day -= 60; // samordningsnummer
        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return null;
        var date = new DateOnly(year, month, day);
        // A 10-digit number born later this year than today belongs to the previous century.
        if (digits.Length == 10 && !value.Contains('+') && date > today) date = date.AddYears(-100);
        return date > today ? null : date;
    }

    /// <summary>Whole years on <paramref name="today"/>, or null when the birth date can't be read.</summary>
    public static int? Age(string? value, DateOnly today)
    {
        if (BirthDate(value, today) is not DateOnly born) return null;
        var age = today.Year - born.Year;
        if (born.AddYears(age) > today) age--;
        return age;
    }

    /// <summary>The second last digit: odd = man, even = woman. Unknown when the number can't be read.</summary>
    public static Gender GenderOf(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Gender.Unknown;
        var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length is not (10 or 12)) return Gender.Unknown;
        return (digits[^2] - '0') % 2 == 1 ? Gender.Male : Gender.Female;
    }

    public static string Text(Gender g) => g switch
    {
        Gender.Male => "Man",
        Gender.Female => "Kvinna",
        _ => "",
    };
}
