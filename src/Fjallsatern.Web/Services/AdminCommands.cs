using Fjallsatern.Core.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Web.Services;

/// <summary>
/// Command-line tasks run with the web app's configuration:
///   dotnet run -- migrate
///   dotnet run -- create-admin someone@example.com     (password from FJS_ADMIN_PASSWORD or prompt)
/// </summary>
public static class AdminCommands
{
    public static async Task<int?> TryRunAsync(WebApplication app, string[] args)
    {
        if (args.Length == 0) return null;
        using var scope = app.Services.CreateScope();
        var sp = scope.ServiceProvider;
        switch (args[0])
        {
            case "migrate":
                await sp.GetRequiredService<AppDbContext>().Database.MigrateAsync();
                await EnsureRolesAsync(sp);
                Console.WriteLine("Database is up to date.");
                return 0;

            case "create-admin" when args.Length >= 2:
                await EnsureRolesAsync(sp);
                var email = args[1];
                var password = Environment.GetEnvironmentVariable("FJS_ADMIN_PASSWORD");
                if (string.IsNullOrEmpty(password))
                {
                    Console.Write("Password: ");
                    password = ReadHidden();
                }
                var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
                var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
                var result = await users.CreateAsync(user, password);
                if (result.Succeeded) result = await users.AddToRoleAsync(user, Roles.Admin);
                if (!result.Succeeded)
                {
                    Console.Error.WriteLine(string.Join("; ", result.Errors.Select(e => e.Description)));
                    return 1;
                }
                Console.WriteLine($"Admin {email} created. Turn on two-factor authentication at first login.");
                return 0;

            default:
                return null;
        }
    }

    public static async Task EnsureRolesAsync(IServiceProvider sp)
    {
        var roles = sp.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var r in new[] { Roles.Admin, Roles.Board, Roles.Member })
            if (!await roles.RoleExistsAsync(r)) await roles.CreateAsync(new IdentityRole(r));
    }

    private static string ReadHidden()
    {
        var s = new System.Text.StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(intercept: true);
            if (k.Key == ConsoleKey.Enter) { Console.WriteLine(); return s.ToString(); }
            if (k.Key == ConsoleKey.Backspace && s.Length > 0) s.Length--;
            else if (!char.IsControl(k.KeyChar)) s.Append(k.KeyChar);
        }
    }
}
