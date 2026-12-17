# Deploying to simply.com (hcs.wijosolutions.se)

This guide puts the app on a simply.com **ASP (Windows) web hosting** plan at `https://hcs.wijosolutions.se`,
with a staging copy at `https://hcs.staging.wijosolutions.se`.

## What simply.com supports, and how this app fits

| Need | simply.com | How this repo handles it |
| --- | --- | --- |
| .NET 10 | Servers have runtimes up to .NET Framework 4.8 only. Newer .NET runs with **self-contained deployment**, which ships the runtime with the app. | Publish with `--runtime win-x86 --self-contained`. |
| 32-bit | App pools run in 32-bit mode. | Runtime `win-x86`. |
| Hosting model | One IIS app pool per hosting plan, so two in-process .NET apps clash. | `AspNetCoreHostingModel` is `OutOfProcess` in the csproj, so this app can share the plan with others. |
| Deploy | Web Deploy 3.6+ on port 8172, plus FTP. | GitHub Actions workflow `Deploy to simply.com`, or the Visual Studio profile `Simply`. |
| MySQL | Included. Extra databases are created in the control panel; all share one user. Reachable from outside on port 3306 with TLS. | Migrations, admin creation and the Access import run **from your own PC** against that database. |
| HTTPS | Free Let's Encrypt per hostname, renewed automatically, with optional "Forced HTTPS". | The app serves `/.well-known/` over HTTP so renewals keep working. |

Sources: simply.com support pages [ASP & ASP.NET](https://www.simply.com/en/support/faq/asp/),
[Self-contained deployment](https://www.simply.com/en/support/faq/asp/361-deploy-net-with-self-contained-deployment-scd/),
[Multiple ASP.NET Core apps](https://www.simply.com/en/support/faq/asp/827-multiple-asp-net-core-5-apps-on-the-same-web-hosting/),
[MySQL administration](https://www.simply.com/en/support/faq/mysql/5-mysql-database-administration/),
[HTTPS (SSL)](https://www.simply.com/en/support/faq/general/123-https-ssl-protection/),
[Subdomains](https://www.simply.com/en/support/faq/general/111-setting-up-subdomains/).

> **Check first:** the plan must be an ASP/Windows plan. A Linux (PHP) plan can't run .NET at all.
> If `wijosolutions.se` is on a Linux plan, ask simply.com to move it or add an ASP plan for this subdomain.

Blazor Server keeps a live connection per user. It uses WebSockets when IIS allows them and falls back to
long polling otherwise, so it works either way, just a little slower without WebSockets.

---

## 1. Subdomain and HTTPS

1. Control panel > **Website > Subdomains**: create `hcs`. Keep the suggested folder (`hcs`, next to `public_html`).
   The folder can't be changed later.
2. Wait until `hcs.wijosolutions.se` resolves (DNS at simply.com: automatic).
3. **Website > HTTPS protection**: choose **Let's Encrypt DV certificate** for `hcs.wijosolutions.se` and activate it.
   Do this before the first deploy, while the folder is still empty.
4. When the certificate is active, turn on **Forced HTTPS** for the hostname.

BankID login only works over HTTPS, and the cookies are marked Secure.

## 2. MySQL database

1. Control panel > **MySQL**: create a database (for example `wijosolutions_se_hcs`).
   Note the **server name**, **database name**, **user** and **password**; they are under MySQL / login details.
2. In phpMyAdmin (https://mysql.simply.com) run `SELECT VERSION();`. The app is built and tested for **MySQL 8**.
   If it says MariaDB, tell the developer before going further.
3. Set the database to `utf8mb4` / `utf8mb4_unicode_ci` (Operations tab in phpMyAdmin) so å, ä, ö are stored correctly.

The connection string, used both on the server and from your PC:

```
server=<server>;port=3306;database=<database>;user=<user>;password=<password>;SslMode=Required
```

## 3. Secrets

Generate two keys **once** and store them in your password manager. Never change them after the import:
the encryption key decrypts personnummer and bank accounts, the lookup key finds members at BankID login.

```bash
openssl rand -base64 32    # Security:EncryptionKey
openssl rand -base64 32    # Security:LookupKey (a different value)
```

(PowerShell 7 without openssl: `[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))`.)

Back the keys up separately from the database. A database backup without the keys can't be read, and that is intended.

## 4. Create the schema, the first admin, and import the data (from your PC)

Run these from the repository root on your own computer (needs the .NET 10 SDK). The `--no-launch-profile`
flag makes the app use the Production settings and only what you pass in, not your local user secrets.

**PowerShell**

```powershell
$env:ConnectionStrings__DefaultConnection = "server=...;port=3306;database=...;user=...;password=...;SslMode=Required"
$env:Security__EncryptionKey = "<encryption key>"
$env:Security__LookupKey     = "<lookup key>"

# 1. Tables and roles
dotnet run --project src/Fjallsatern.Web --no-launch-profile -- migrate

# 2. First admin (asks for a password, at least 12 characters)
dotnet run --project src/Fjallsatern.Web --no-launch-profile -- create-admin you@example.com

# 3. Access data: export to CSV, import, then delete the CSV folder
tools/Fjallsatern.Import/Export-Access.ps1 -Database Fjdb2001b.accdb -OutFolder csv
$env:FJS_ENCRYPTION_KEY = $env:Security__EncryptionKey
$env:FJS_LOOKUP_KEY     = $env:Security__LookupKey
dotnet run --project tools/Fjallsatern.Import -- csv $env:ConnectionStrings__DefaultConnection
Remove-Item -Recurse csv
```

**bash** is the same with `export NAME=value` and `tools/Fjallsatern.Import/export-access.sh Fjdb2001b.accdb csv`.

Read the "rows to review" list the import prints (see the README). Run the import only once, on an empty database.

## 5. Production settings on the server

Settings are **not** deployed from git. They live in one file on the server, which deploys never overwrite.

1. Copy [`deploy/appsettings.Production.example.json`](../deploy/appsettings.Production.example.json) to a file
   named `appsettings.Production.json` on your PC (outside the repository) and fill in:
   * `ConnectionStrings:DefaultConnection`: from step 2.
   * `Security:EncryptionKey` and `Security:LookupKey`: the same values used for the import.
   * E-mail for invitations and password resets, either way (while neither is set, the Användare page shows
     the invitation link for you to send yourself):
     * **Microsoft 365 (wijosolutions.se)**: `GraphMail:TenantId/ClientId/ClientSecret` plus `Smtp:From` /
       `Smtp:FromName`, with `Smtp:Host` empty. See "E-mail through Microsoft 365" below.
     * **SMTP**: `Smtp:Host/Port/UserName/Password/From`, e.g. `websmtp.simply.com`, port 587, for a mailbox hosted at simply.com.
   * `BankId:*`: leave empty until the Idura account exists (step 7). While empty, the login page shows "BankID är inte konfigurerat ännu" instead of the BankID button,
     and admins can still log in with e-mail and password.
   * `DataProtection:KeyPath`: keep `App_Data/keys`. Without it everyone is logged out whenever the app pool restarts.
   * `AllowedHosts`: `hcs.wijosolutions.se`.
2. Upload it by FTP into the subdomain folder (the same folder the app is deployed to). FTP details are in the
   control panel under login details.

IIS sends every request to the app, and the app only serves files from `wwwroot` and `.well-known`,
so this file can't be downloaded from the web.

## 6. Deploy the app

### Option A: GitHub Actions (recommended, and how Claude deploys)

Same setup as the Skumpa project, with two environments:

| Environment | Site | Database | Settings file on the server |
| --- | --- | --- | --- |
| `staging` | https://hcs.staging.wijosolutions.se | `wijosolutions_se_db_hcs_staging` | `appsettings.Staging.json` |
| `production` | https://hcs.wijosolutions.se | `wijosolutions_se_db_hcs` | `appsettings.Production.json` |

1. GitHub > repository **Settings > Environments**: create `staging` and `production`.
   If you want to approve every production deploy, add yourself under **Required reviewers** on `production`.
2. **Settings > Secrets and variables > Actions** (repository level is fine; names match Skumpa):

   | Kind | Name | Value |
   | --- | --- | --- |
   | Secret | `WEBDEPLOY_PASSWORD` | the Web Deploy / FTP password (one user for both sites) |
   | Variable | `APP_SITE_PRODUCTION` | `hcs.wijosolutions.se` |
   | Variable | `APP_SITE_STAGING` | `hcs.staging.wijosolutions.se` |
   | Secret | `DB_CONNECTION_PRODUCTION` | connection string to `wijosolutions_se_db_hcs`. When set, migrations run before each deploy |
   | Secret | `DB_CONNECTION_STAGING` | connection string to `wijosolutions_se_db_hcs_staging` |

   As in Skumpa, the Web Deploy server (`nt40.unoeuro.com`) and user (`wijosolutions.se`) are written in the
   workflow itself (`MSDEPLOY_SERVER`, `MSDEPLOY_USER` at the top of `.github/workflows/deploy.yml`);
   change them there if the control panel differs.

3. Deploy in either of these ways:
   * **Actions > Deploy to simply.com > Run workflow**: choose `staging` or `production`, and `all`, `migrations` or `app`.
   * Push the commit to the branch `deploy/staging` or `deploy/production` (always migrations + app). This is how
     Claude deploys, because it can push branches but can't press "Run workflow":
     `git push origin main:deploy/staging`, check the test site, then `git push origin main:deploy/production`.

The workflow runs the tests, runs migrations (if the environment's `DB_CONNECTION_*` secret is set), publishes a
self-contained win-x86 build with `ASPNETCORE_ENVIRONMENT` set to `Staging` or `Production` in `web.config`, and sends
it with Web Deploy. App-offline is on during the copy. Files that exist only on the server (the settings file,
`App_Data`) are never replaced or deleted. Pushes to `main` do **not** deploy.

**Staging setup** follows steps 1 to 5 for `hcs.staging.wijosolutions.se`, with these differences:
* Its settings file is named `appsettings.Staging.json` (same content as the example), uploaded to the staging folder.
* Use **its own** encryption and lookup keys, so a leak of staging can't decrypt production data.
* Fill it with test data, or an import of the Access file if you accept real personal data on staging.
* Idura: add `https://hcs.staging.wijosolutions.se/signin-bankid` as a second callback URL, or use a separate test application.

If the deploy can't find a site, ask simply.com support what Web Deploy site name the subdomain has and put that in
`APP_SITE_PRODUCTION` / `APP_SITE_STAGING`.

### Option B: Visual Studio

Open the profile `Simply` (`src/Fjallsatern.Web/Properties/PublishProfiles/Simply.pubxml`, server `nt40.unoeuro.com`,
user `wijosolutions.se`), then **Build > Publish > Simply > Publish**. Visual Studio asks for the password
and stores it in `Simply.pubxml.user`, which git ignores.

### After the first deploy

1. Open https://hcs.wijosolutions.se and log in with the admin from step 4.
2. Turn on two-factor authentication for the admin straight away (`/Account/Manage/TwoFactorAuthentication`).
3. If you see "HTTP Error 500.30" or 503: check `appsettings.Production.json` (a typo in JSON stops the app),
   then restart the app pool in the control panel. For details, temporarily set `stdoutLogEnabled="true"` in the
   deployed `web.config`, reload the page, read `logs\stdout_*.log` by FTP, and turn it off again.

## Own address: app.fjallsatern.se

The same site can answer on more host names. Production: `app.fjallsatern.se` and `hcs.wijosolutions.se`;
staging: `app.staging.fjallsatern.se` and `hcs.staging.wijosolutions.se`.

1. **simply.com**: add `fjallsatern.se` to the account as a DNS service/alias domain (Website > domain alias) and
   point `app.fjallsatern.se` (and `app.staging.fjallsatern.se`) at the **same folder** as `hcs` (`hcs.staging`).
2. **DNS for fjallsatern.se** (wherever it is managed): `CNAME app -> hcs.wijosolutions.se` and
   `CNAME app.staging -> hcs.staging.wijosolutions.se`. If the DNS lives at simply.com, the alias creates these.
3. **HTTPS**: Website > HTTPS protection > Let's Encrypt for each new name (once DNS points to simply.com).
4. **Settings file** on the server:
   ```json
   "App": { "PublicHost": "app.fjallsatern.se" },
   "AllowedHosts": "app.fjallsatern.se;hcs.wijosolutions.se"
   ```
   (staging: `app.staging.fjallsatern.se;hcs.staging.wijosolutions.se`). With `PublicHost` set, the old name
   redirects to the new one, so e-mail links, logins and callbacks all use one address. Leave `PublicHost` empty
   until the new name works with HTTPS, otherwise the site redirects to an address that doesn't answer yet.

   Links in e-mail only: **Systeminställningar > E-post > Adress i länkar i e-post** (e.g. `app.staging.fjallsatern.se`)
   wins over `App:PublicHost` for links in mail, without redirecting the site. It is stored in each environment's own
   database, so staging and production keep their own value. Every name the site answers on must be in `AllowedHosts`.
5. **Callbacks** registered elsewhere must use the new name: Idura (BankID)
   `https://app.fjallsatern.se/signin-bankid`, Spiris `https://app.fjallsatern.se/integrations/spiris/callback`.

## E-mail through Microsoft 365

Microsoft is turning off SMTP basic authentication in Exchange Online by default from the end of December 2026,
so the app sends through Microsoft Graph with an app registration instead.

1. Microsoft 365 admin center: create a **shared mailbox** `noreply@wijosolutions.se` (no licence needed).
2. [Entra admin center](https://entra.microsoft.com) > **App registrations > New registration**, name e.g.
   "Fjällsätern HCS e-post", single tenant, no redirect URI. Note the **Application (client) ID**.
3. **Certificates & secrets > New client secret** (e.g. 24 months). Copy the **Value** at once.
4. **API permissions > Add a permission > Microsoft Graph > Application permissions > Mail.Send**, then
   **Grant admin consent**.
5. Recommended: limit the app to that one mailbox, so it can't send as anyone else
   ([RBAC for Applications in Exchange Online](https://learn.microsoft.com/exchange/permissions-exo/application-rbac)).
6. In `appsettings.Production.json` / `appsettings.Staging.json`:
   ```json
   "Smtp": { "From": "noreply@wijosolutions.se", "FromName": "Fjällsätern" },
   "GraphMail": { "TenantId": "wijosolutions.se", "ClientId": "<client id>", "ClientSecret": "<secret value>" }
   ```
   Then restart the app pool. Put a reminder in the calendar to renew the secret before it expires.

## 7. BankID through Idura (when the account exists)

1. Sign up at [idura.eu](https://www.idura.eu) (formerly Criipto). Create a **domain**, e.g. `fjallsatern.idura.broker`.
   Start with a test domain: it uses BankID test users and costs nothing.
2. Create an **application** in that domain:
   * Callback URL: `https://hcs.wijosolutions.se/signin-bankid`
   * Turn on **OAuth2 code flow** and choose client secret. Copy the secret when shown; it is shown only once.
   * Enable **Swedish BankID**.
3. Put the values in `appsettings.Production.json` on the server and upload it again:
   ```json
   "BankId": {
     "Authority": "https://fjallsatern.idura.broker",
     "ClientId": "<the application's client id / realm>",
     "ClientSecret": "<client secret>",
     "AcrValues": "urn:grn:authn:se:bankid"
   }
   ```
4. Restart the app pool (settings are read at startup) and try "Logga in med BankID".
5. For real members, switch to a production domain in Idura, which needs a paid plan and a signed agreement,
   and update `Authority`, `ClientId` and `ClientSecret`.

## Updating later

* Code: run the **Deploy to simply.com** workflow, or push to `deploy/staging` and then `deploy/production`.
* New database migrations: run automatically when `DB_CONNECTION_PRODUCTION` is set; otherwise run step 4's `migrate` command from your PC **before** deploying.
* Settings: edit `appsettings.Production.json` (or `appsettings.Staging.json`) by FTP and restart the app pool.
