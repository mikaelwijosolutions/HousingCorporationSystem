# HousingCorporationSystem

Member and annual-fee system for the Fjällsätern timeshare association. It replaces the Access database
`Fjdb2001b.accdb` with a .NET 10 Blazor app on MySQL, where members log in with Swedish BankID and see
only their own shares, weeks and invoices.

## Projects

| Project | What it does |
| --- | --- |
| `src/Fjallsatern.Core` | Domain model, EF Core `AppDbContext` (MySQL), per-member query filters, encryption, invoice logic |
| `src/Fjallsatern.Web` | Blazor Web App (interactive server) with MudBlazor, ASP.NET Core Identity and BankID via Idura |
| `tools/Fjallsatern.Import` | One-off import of the Access tables (exported as CSV) into an empty database |
| `tests/Fjallsatern.Tests` | xUnit tests: data isolation, BankID matching, encryption, import |

## How members are kept apart

* Pages never take a member id from the URL. `MemberData.OpenAsync()` creates a database context bound to
  the signed-in user's `DataScope`, and global query filters on `Members`, `Ownerships`, `Invoices` and
  `Contacts` only return that member's rows. Admin and Board roles see everything.
* A context without a scope sees no personal data at all (default deny). Tests in `IsolationTests.cs` check this.
* Members log in with BankID only. On every login the personnummer from BankID is matched against the
  register (keyed HMAC lookup); the login is refused if no active member, or more than one, matches.
* Staff log in with e-mail and password (12+ characters, lockout after 5 tries) and should turn on 2FA.
  A Systemadmin invites them on **Administration > Användare**; they get an e-mail link where they choose their password.
  An e-mail user can also be linked to a share owner, and then sees that owner's data under Mina sidor.
  A BankID login for that owner signs in to the same account.
* Personnummer and bank account numbers are encrypted at rest with AES-256-GCM. Admins can reveal them,
  and each reveal is logged.

## Permissions

Staff permissions are Identity roles and can be combined on one user:

| Permission | Role | Gives |
| --- | --- | --- |
| Systemadmin | `SystemAdmin` | Everything: the Administration pages, users and all permissions, **Administration > Integrationer** (OAuth2 settings for external systems) |
| Administratör | `Administrator` | The Administration pages and users, but may only grant permissions up to their own level (Administratör, Skriva, Läsa, plus Rapporter/Exportera if they have them) and can't change a Systemadmin |
| Skriva | `Write` | Own data and cabin on Mina sidor; may change contact details and answer arrivals |
| Läsa | `Read` | Own data and cabin on Mina sidor, read-only (unless also Skriva) |
| Rapporter | `Reports` | Reports, including the member register export to Excel |
| Exportera | `Export` | Exports to the accounting system, e.g. customers to Spiris (policy ready for the export) |

Läsa and Skriva give no admin access: those users only see their own linked share owner on Mina sidor.
Systemadmin, Administratör, Rapporter and Exportera see every member's data.
The old Integrera permission (`Integrate`) is no longer assignable and grants nothing; integrations are Systemadmin-only.
Nobody can delete, lock or take Systemadmin/Administratör away from themselves, and there is always at least one Systemadmin.
The migration that added these turned the old `Admin` role into Systemadmin and `Board` into Läsa.

## Integrations (Spiris)

Spiris (formerly Visma eAccounting) uses OAuth2 authorization code. Register an app in the Spiris Developer Portal,
add the redirect URI shown on the Integrationer page (`https://<site>/integrations/spiris/callback`), then save the client id
and secret on that page and click **Anslut till Spiris**. The secret and tokens are stored AES-GCM encrypted with
`Security:EncryptionKey`. The access token (1 hour) is refreshed automatically with the refresh token.

## Configuration

Keep secrets in user secrets locally and in environment variables or a secret store in production.

| Setting | Meaning |
| --- | --- |
| `ConnectionStrings:DefaultConnection` | MySQL 8 connection string |
| `Security:EncryptionKey` | Base64 of 32 random bytes (`openssl rand -base64 32`). Never change it after import |
| `Security:LookupKey` | Base64 of 32 random bytes, a different value. Never change it after import |
| `BankId:Authority` | Your Idura domain, e.g. `https://fjallsatern.idura.broker` |
| `BankId:ClientId` / `BankId:ClientSecret` | From the Idura dashboard; register `https://<site>/signin-bankid` as callback |
| `BankId:AcrValues` | `urn:grn:authn:se:bankid` (user chooses), or `...:same-device` / `...:qr` |
| `Smtp:Host`, `Port`, `UserName`, `Password`, `From` | Mail server for invitations and password resets (simply.com: `websmtp.simply.com`, 587) |
| `DataProtection:KeyPath` | Folder for ASP.NET data-protection keys in production, so logins survive restarts |

Losing the encryption keys makes personnummer and bank accounts unreadable, so back them up separately from the database.

## Getting started

```bash
# 1. Database and secrets
mysql -uroot -e "CREATE DATABASE fjallsatern CHARACTER SET utf8mb4;"
cd src/Fjallsatern.Web
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "server=localhost;database=fjallsatern;user=...;password=..."
dotnet user-secrets set "Security:EncryptionKey" "$(openssl rand -base64 32)"
dotnet user-secrets set "Security:LookupKey" "$(openssl rand -base64 32)"

# 2. Create the schema and the first admin
dotnet run -- migrate
dotnet run -- create-admin you@example.com   # gets Systemadmin

# 3. Import the Access data (see below), then start the app
dotnet run
```

## Deploying

The app runs on simply.com web hosting at https://hcs.wijosolutions.se. See [docs/deploy-simply.md](docs/deploy-simply.md)
for the subdomain, HTTPS, MySQL, secrets, the GitHub Actions deploy and BankID setup.

## Importing from Access

1. Export the tables to CSV: on Windows run `tools/Fjallsatern.Import/Export-Access.ps1 -Database Fjdb2001b.accdb -OutFolder csv`
   (needs the Microsoft Access Database Engine), or on Linux/macOS `tools/Fjallsatern.Import/export-access.sh Fjdb2001b.accdb csv` (needs mdbtools).
2. Run the import with the same keys the web app uses:
   ```bash
   FJS_ENCRYPTION_KEY=... FJS_LOOKUP_KEY=... dotnet run --project tools/Fjallsatern.Import -- csv "<connection string>"
   ```
3. Read the list of rows to review that it prints. On the current Access file it reports about 25, such as
   ownership rows with no Ägarid or category, and two pairs of members who share a personnummer.
   Those members can't log in with BankID until the register is fixed.

The CSV files contain personal data. Delete them after the import and never commit them.

### Bringing in later changes from Access

The old Access system stays in use for a while. **Administration > Import från Access** (Systemadmin only) takes an
updated `.accdb`, reads it with the pure managed `JetDatabaseReader` (no Access driver needed on the web host), and lists
every difference: new, changed and removed members, ownership rows, shares and their weeks, weeks, fee years and other
contacts. Nothing changes until each one is approved, one at a time or the ticked ones together.

* Keys: members by Ägarid (a changed Ägarid is matched by personnummer), shares by Andelsid, ownership rows by share +
  Ägarid, weeks by number, fee years by year, other contacts by their id.
* Personnummer and bank account are compared decrypted in memory and are never shown or logged, only named as changed.
* A baseline of keyed hashes (no values) records what Access held when a record was last decided on. Records Access
  hasn't changed since are not shown again, so edits made in the app are kept. When both changed, the change is marked
  **Konflikt**. On the first run there is no baseline: every difference is shown, and fields the member change log shows
  were edited in the app are marked as conflicts.
* Members gone from Access become former members; shares are never deleted; ownership rows with invoices are not deleted.
* Every decision is logged on the page, member changes also in the member change log and ownership changes in the share log.
  The uploaded file is written to `App_Data/import` only while it is read, then deleted.

## Known decisions and limits

* MySQL access uses Oracle's `MySql.EntityFrameworkCore` 10, because Pomelo has no EF Core 10 release.
  It doesn't support column collations, JSON columns or reading `DateOnly`, so the code works around each one,
  and Identity passkeys are turned off.
* `Ägarkategori` meanings come from the field description in Access: 10 = städvecka, 11 = huvudägare, 12 = medägare, 22 = BRFFS.
* Arrival answers ("Veckans gäster", Mina sidor) are new and use ISO week numbers (Monday to Sunday). One answer per
  house-week and year, shared by all owners of the share. Some years have a week 53, which no share owns.
* Invoices are one row per ownership and year, replacing the Access `Betalt`/`Avgift 1-3` flags that were reset every year.
* Still to port: the printed reports (invoices, reminders, labels, member lists) as PDFs, ownership transfers, and the Visma export.
