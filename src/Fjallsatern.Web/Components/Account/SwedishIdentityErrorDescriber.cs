using Microsoft.AspNetCore.Identity;

namespace Fjallsatern.Web.Components.Account;

/// <summary>Identity's validation messages in Swedish, so nothing English reaches the account pages.</summary>
public sealed class SwedishIdentityErrorDescriber : IdentityErrorDescriber
{
    private static IdentityError E(string code, string text) => new() { Code = code, Description = text };

    public override IdentityError DefaultError() => E(nameof(DefaultError), "Ett okänt fel inträffade.");
    public override IdentityError ConcurrencyFailure() => E(nameof(ConcurrencyFailure), "Uppgifterna har ändrats av någon annan. Ladda om sidan och försök igen.");
    public override IdentityError PasswordMismatch() => E(nameof(PasswordMismatch), "Fel lösenord.");
    public override IdentityError InvalidToken() => E(nameof(InvalidToken), "Länken är ogiltig eller har gått ut. Be om en ny inbjudan eller återställ lösenordet igen.");
    public override IdentityError RecoveryCodeRedemptionFailed() => E(nameof(RecoveryCodeRedemptionFailed), "Återställningskoden kunde inte användas.");
    public override IdentityError LoginAlreadyAssociated() => E(nameof(LoginAlreadyAssociated), "Det finns redan en användare med den inloggningen.");
    public override IdentityError InvalidUserName(string? userName) => E(nameof(InvalidUserName), $"Användarnamnet '{userName}' är ogiltigt. Det får bara innehålla bokstäver och siffror.");
    public override IdentityError InvalidEmail(string? email) => E(nameof(InvalidEmail), $"E-postadressen '{email}' är ogiltig.");
    public override IdentityError DuplicateUserName(string userName) => E(nameof(DuplicateUserName), $"Användarnamnet '{userName}' används redan.");
    public override IdentityError DuplicateEmail(string email) => E(nameof(DuplicateEmail), $"E-postadressen '{email}' används redan.");
    public override IdentityError InvalidRoleName(string? role) => E(nameof(InvalidRoleName), $"Rollnamnet '{role}' är ogiltigt.");
    public override IdentityError DuplicateRoleName(string role) => E(nameof(DuplicateRoleName), $"Rollen '{role}' finns redan.");
    public override IdentityError UserAlreadyHasPassword() => E(nameof(UserAlreadyHasPassword), "Användaren har redan ett lösenord.");
    public override IdentityError UserLockoutNotEnabled() => E(nameof(UserLockoutNotEnabled), "Spärr är inte aktiverat för den här användaren.");
    public override IdentityError UserAlreadyInRole(string role) => E(nameof(UserAlreadyInRole), $"Användaren har redan rollen '{role}'.");
    public override IdentityError UserNotInRole(string role) => E(nameof(UserNotInRole), $"Användaren har inte rollen '{role}'.");
    public override IdentityError PasswordTooShort(int length) => E(nameof(PasswordTooShort), $"Lösenordet måste vara minst {length} tecken.");
    public override IdentityError PasswordRequiresUniqueChars(int uniqueChars) => E(nameof(PasswordRequiresUniqueChars), $"Lösenordet måste innehålla minst {uniqueChars} olika tecken.");
    public override IdentityError PasswordRequiresNonAlphanumeric() => E(nameof(PasswordRequiresNonAlphanumeric), "Lösenordet måste innehålla minst ett specialtecken (till exempel ! eller #).");
    public override IdentityError PasswordRequiresDigit() => E(nameof(PasswordRequiresDigit), "Lösenordet måste innehålla minst en siffra (0-9).");
    public override IdentityError PasswordRequiresLower() => E(nameof(PasswordRequiresLower), "Lösenordet måste innehålla minst en liten bokstav (a-z).");
    public override IdentityError PasswordRequiresUpper() => E(nameof(PasswordRequiresUpper), "Lösenordet måste innehålla minst en stor bokstav (A-Z).");
}
