# Infrastructure

**Local Docker**, the capped **dev** environment and the low-cost **live** environment (our own books,
#668) exist. The production environment of the design doc is not built until before pilot 1, and only
after Villem approves its cost (decided 5 Nov).

Bicep for the Azure environments. Region: Sweden Central; live is in North Europe (see live, "If Azure
refuses the Burstable size").

## Your own identifiers

The subscription id, the address for alerts, the deploying service principal's id and the ids of the Entra
app registration and directory that live signs people in through are not in the repository. They are not
secrets, but together they point at one owner's environment. The scripts read them
from the environment, or from the git-ignored file `infra/.env`: copy `infra/env.example` and fill it in. A
variable already set in the environment wins over the file. A hoster with modules of their own also writes the
settings of their live server there ("A server with modules of your own" below).

The commands on this page use `$AZURE_SUBSCRIPTION_ID` (bash or zsh; in PowerShell write
`$env:AZURE_SUBSCRIPTION_ID`). To have it in your shell: `set -a; . infra/.env; set +a`. That reads the file as
shell code, so the file needs Unix line endings, and it replaces a value that is already set. A line of a hoster's own
server may not survive that (a hyphen in a name, a space or `;` in a value). The scripts read those lines from the file,
literally, and `deploy.sh` refuses when the shell has another value for one.

## dev

| What | Where |
| --- | --- |
| Web app | https://app.dev.newdayerp.com |
| REST, MCP, token service | https://api.dev.newdayerp.com (`/health`, `/mcp`, `/openapi/v1.json`, `/.well-known/openid-configuration`) |

The server runs as environment **`Staging`**, never `Development` or `Testing` (development stand-ins
trust those names; #194 item 6). A release is started by hand: the workflow
`.github/workflows/deploy-dev.yml` (manual start), or the scripts below.

### Signing in

Two seeded dev users, each with a password generated at the first deployment and kept only in Key Vault:

| User | Role | Password secret |
| --- | --- | --- |
| `admin@dev` | Admin, every company | `identity-dev-password-admin` |
| `accountant@dev` | Accountant, the Estonian demo company | `identity-dev-password-accountant` |

```
vault="$(az keyvault list --subscription $AZURE_SUBSCRIPTION_ID -g rg-newdayerp-dev --query "[0].name" -o tsv)"
az keyvault secret show --subscription $AZURE_SUBSCRIPTION_ID \
  --vault-name "$vault" -n identity-dev-password-admin --query value -o tsv
```

(Reading needs a Key Vault data role on the vault, e.g. Key Vault Secrets User; `deploy.sh` gives the
person deploying Secrets Officer.) Open https://app.dev.newdayerp.com, or connect an MCP client to
`https://api.dev.newdayerp.com/mcp` (client id `newday-mcp`; loopback redirects and claude.ai's callback
are registered) and approve the consent page.

Password sign-in is `Identity:DevPasswordSignIn`: off by default, refused in Production, and never
together with the password-less development page. Token signing and encryption keys are the Key Vault
certificates `identity-signing` and `identity-encryption`, so tokens survive restarts. Real sign-in
(Entra) comes with #46.

### What `infra/dev` creates

| Resource group | Contents |
| --- | --- |
| `rg-newdayerp-dev` | Log Analytics (30 days, 1 GB/day cap), Key Vault (RBAC), Storage (LRS), virtual network, Container Apps environment `cae-newdayerp-dev` (consumption, in the network), container registry (ACR Basic), one managed identity per workload, the database (see below), container apps `server` and `web`, job `migrate`, managed certificates, the monthly budget |
| `rg-newdayerp-guard` | Kill-switch Logic App and the budget action group; the database office-hours schedule (`la-newdayerp-dev-pg-start`, `la-newdayerp-dev-pg-stop`) |
| `rg-newdayerp-shared` | (from `infra/shared`) DNS zone; dev adds CNAME and `asuid` TXT records for `api.dev` and `app.dev` |

- **Database: temporary container fallback.** Azure refuses Burstable PostgreSQL Flexible Server
  (B1ms, B2s; every zone; `SkuNotAvailable`) in Sweden Central for this subscription, while it works in
  other regions. A support request asks to enable it. Until then
  `postgresMode = 'container'` (the default in `main.bicep`) runs **PostgreSQL 17 as the container app
  `postgres`** (official image copied into the dev registry, 0.5 vCPU / 1 GiB, exactly one replica),
  data on the Azure Files share `pgdata` in the dev storage account, reachable only inside the Container
  Apps environment as `postgres:5432` (TCP, no TLS; traffic stays in the environment's network). Dev only:
  no managed backups or point-in-time restore; never run two replicas or revisions on the share
  (`deploy.sh` stops it before updating; do the same before any manual change). The image is
  PostgreSQL 17 pinned by digest in the dev registry. The storage account accepts data access only from
  the apps' subnet. Rotating `db-owner-password` does not reach an initialised database by itself:
  also run `ALTER ROLE newday_owner PASSWORD ...` inside the container (`az containerapp exec`).
  When Burstable is granted: deploy with `-p postgresMode=flexible` (Flexible Server B1ms, 32 GB,
  VNet-integrated, no public endpoint, `postgres.bicep`); the dev data is recreated by the seed.
- **Database roles.** The admin login `newday_owner` owns the tables and runs migrations (job
  `migrate`: `dotnet NewDay.Server.dll migrate`); the server runs as `newday_app`, which the job creates
  and grants rows only (no table ownership, no temporary tables, so it cannot disable the append-only
  triggers). Passwords: Key Vault `db-owner-password`, `db-app-password`.
- **Apps.** `server` (NewDay.Server, 0.5 vCPU / 1 GiB) and `web` (static build behind nginx,
  0.25 vCPU / 0.5 GiB), both scale to zero (first request after idle takes a few seconds) and at most
  one replica. Secrets are Key Vault references, each readable only by the identity that needs it
  (`id-newdayerp-dev-server`, `-migrate`, `-postgres`; `-web` reads none). Images live in the dev
  registry; certificates are Azure-managed (DigiCert, allowed by CAA).
- **Office hours.** The database starts at 07:00 on weekdays and stops at 20:00 every day
  (Europe/Tallinn). Outside those hours `/health` answers 503 and sign-in fails. To use it anyway:
  `az rest --method post --url "https://management.azure.com/subscriptions/$AZURE_SUBSCRIPTION_ID/resourceGroups/rg-newdayerp-dev/providers/Microsoft.App/containerApps/postgres/start?api-version=2024-03-01"`
  (with Flexible Server: `az postgres flexible-server start ... -n psql-newdayerp-dev`); the 20:00
  schedule stops it again. A deploy outside office hours starts it too.
- **Deploy identity.** Entra app `newdayerp-dev-deploy` with one federated credential
  (`repo:<owner>@<owner id>/<repository>@<repository id>:ref:refs/heads/main`: this organisation's OIDC
  tokens carry the owner and repository ids in the subject) and no secret. Rights: the custom role
  "New Day dev: deployer" on `rg-newdayerp-dev` (container apps and jobs, start/stop PostgreSQL) and
  AcrPush on the registry. The repository variables `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`,
  `AZURE_SUBSCRIPTION_ID` hold its identifiers; there are no Azure secrets in GitHub.

**Cost guard.** Budget of 100 (billing currency) per month on `rg-newdayerp-dev`: email at 50% and
80% actual and at 80% and 100% forecast. At 100% actual the action group runs the kill-switch Logic App,
which stops every PostgreSQL flexible server and Container App in the dev group (data is kept) and
disables the database start schedule. Budget data lags up to about a day, so this is a soft cap. The
kill switch has Contributor on the dev group only (and may disable the start schedule); the schedule
has a custom start/stop role on the dev group only. A deploy refuses to run while the apps are stopped.
To resume after a kill: re-enable `la-newdayerp-dev-pg-start`, then
`az rest --method post --url "https://management.azure.com/subscriptions/$AZURE_SUBSCRIPTION_ID/resourceGroups/rg-newdayerp-dev/providers/Microsoft.App/containerApps/server/start?api-version=2024-03-01"` (and `web`, `postgres`).

**Monthly cost estimate** (Sweden Central list prices, USD):

| Item | Estimate |
| --- | --- |
| PostgreSQL container, ~290 h (office hours), mostly idle rate | ~3–5 (about 12 if left running) |
| Azure Files share for its data (pay for use, transaction optimized) | ~1 |
| Container registry Basic | 5 |
| Container Apps `server`, `web`, job (scale to zero; free grant covers light use) | 0–3 |
| Log Analytics (1 GB/day cap; first 5 GB/month free) | 0–2 |
| DNS zones (public and private), Key Vault, Logic Apps, storage | ~1.5 |
| Load balancer and public address of the environment's network (Azure's own group `ME_cae-newdayerp-dev_...`; billed even while everything is stopped) | ~21 |
| **Total** | **~32–39** (about 46 if the database never stops) |

With Flexible Server B1ms instead of the container: compute ~6 (office hours) plus 32 GB storage ~4,
so about 38–43 in total.

The load balancer line was missing from this table until 9 Dec 2026. The bill for 5 Nov to 8 Dec 2026,
with everything stopped since 6 Nov: 21.5 EUR for the load balancer and the public address, 6.1 EUR for
the dev group itself (5 of it the registry).

### Deploy or update (idempotent)

```
bash infra/dev/deploy.sh
```

Needs Owner on the subscription (it assigns roles), `az`, `openssl`, and Docker only when no image is
deployed yet. It deploys the base, creates any missing secret and certificate in Key Vault (never
printed), deploys the rest with the images that are running (or `SERVER_IMAGE`/`WEB_IMAGE`), and runs
`release.sh` (migrations, rollout, health check). A routine release is the workflow, or by hand:
`infra/dev/build-images.sh <tag>` then `infra/dev/release.sh <server-image> <web-image>`.

The budget start date is set to the current month on each deploy. Test the kill switch by posting to
its trigger URL; it lists and stops what runs.

### Tear down

Stop (keeps data, costs storage and the registry only): POST `.../containerApps/<name>/stop` (as above) for `server`, `web` and
`postgres` (or `az postgres flexible-server stop`), and disable `la-newdayerp-dev-pg-start`.

Remove completely (note the vault's name first,
`az keyvault list --subscription $AZURE_SUBSCRIPTION_ID -g rg-newdayerp-dev`; afterwards
`az keyvault list-deleted --subscription $AZURE_SUBSCRIPTION_ID` shows it):

```
az group delete --subscription $AZURE_SUBSCRIPTION_ID -n rg-newdayerp-dev --yes
az group delete --subscription $AZURE_SUBSCRIPTION_ID -n rg-newdayerp-guard --yes
az network dns record-set cname delete -g rg-newdayerp-shared -z newdayerp.com -n api.dev --yes --subscription $AZURE_SUBSCRIPTION_ID
az network dns record-set cname delete -g rg-newdayerp-shared -z newdayerp.com -n app.dev --yes --subscription $AZURE_SUBSCRIPTION_ID
az network dns record-set txt delete -g rg-newdayerp-shared -z newdayerp.com -n asuid.api.dev --yes --subscription $AZURE_SUBSCRIPTION_ID
az network dns record-set txt delete -g rg-newdayerp-shared -z newdayerp.com -n asuid.app.dev --yes --subscription $AZURE_SUBSCRIPTION_ID
az keyvault purge --subscription $AZURE_SUBSCRIPTION_ID -n <vault>   # after the group is gone; otherwise it waits 7 days
```

The custom roles ("New Day dev: …") and the Entra app `newdayerp-dev-deploy` stay; delete them with
`az role definition delete` and `az ad app delete` if dev is gone for good.

## live

Our own books, on the cheapest setup that keeps them safe (#668; Villem, 9 Dec 2026), so they stop
living on a laptop. It is **not** the design doc's production environment (Platform > Operations), which
is still built before pilot 1.

| What | Where |
| --- | --- |
| Web app | https://live.newdayerp.com |
| REST, MCP, token service | https://api.live.newdayerp.com (`/health`, `/mcp`, `/openapi/v1.json`, `/.well-known/openid-configuration`) |

The books have been here since 10 Dec 2026 (Villem's word that day): the database and the attachment
files of the laptop's stack were brought in as they were ("Bring a database in from elsewhere" below).
The laptop's copy is not the books any more.

Where it differs from the design doc, each on purpose:

| Design doc | live | Why |
| --- | --- | --- |
| Sweden Central | North Europe (Villem, 9 Dec 2026) | Sweden Central had no Burstable PostgreSQL to give this subscription (see "If Azure refuses the Burstable size") |
| General Purpose PostgreSQL, zone-redundant, geo-redundant backup, "no Burstable" | Burstable B1ms, one zone, local backups with 35 days of point-in-time restore | Cost; one small company |
| Database and storage reachable only inside a private network | No private network (Villem, 9 Dec 2026): the database admits Azure addresses only, over TLS, with long random passwords; `privateNetwork = true` would give the environment a network of its own | The network costs about 21 a month more (see "Private network or not") |
| At least 2 replicas of each app | One replica that sleeps when unused and wakes on a request and once a night | Cost |
| Sign-in through Entra ID only | Environment `Staging` and the dev tenant's fixed ids. People sign in through Entra ID only (since 31 Dec 2026); a new environment lets `admin@dev` in with a password until its first person is invited | The product cannot yet create a tenant or a first administrator in `Production` (spec tenancy, decision 5) |
| Blob storage (GZRS), a container per tenant | The local-folder blob store on an Azure Files share (ZRS), backed up daily | No Azure Blob implementation of `IBlobStore` yet |
| Key store on its own server with short backups | `newday_keys` on the same server | Cost |
| Front Door Premium with WAF | The Container Apps ingress, with an optional IP allow-list | Deferred in the design doc too |
| Deploys from GitHub Actions with an approval | `infra/live/deploy.sh` run by a person with Owner | No deploy identity may reach the books yet |

### Private network or not

`privateNetwork` in `infra/live/main.bicepparam`. The template has no default for it: it is money
against exposure, so it is Villem's decision, and `deploy.sh` refuses to run when the file does not say
it. **Decided on 9 Dec 2026 (PR #672): `false`, no private network.** Neither the Container Apps
environment nor the database can move into or out of a network afterwards, so changing it later means
building the environment again and moving the data.

- **`false` (chosen).** Azure hosts the environment. The database has a public endpoint whose
  firewall admits Azure addresses only: the environment has no fixed outbound address, so the rule cannot
  be narrower, and anything hosted in Azure, in any tenant, can reach the port. What then stands between
  it and the books is TLS and the two database passwords (32 random characters each), the owner's
  included. The storage account is reached over its public endpoint, from anywhere, with the account key.
  That Azure bills nothing extra for such an environment follows from its networking page (the load
  balancer comes "when you deploy ... into your own network") but is not confirmed by a bill yet: after
  the first deployment, check that no `ME_...` group appeared.
- **`true`.** The apps and the database share a virtual network: the database has no public endpoint and
  the storage account admits only the apps' subnet. Azure then puts a load balancer and a public address
  in a resource group of its own (`ME_cae-newdayerp-live_...`) and bills them whether or not anything
  runs: about 21 a month. dev is built this way and was billed 17.92 + 3.58 EUR for them from 5 Nov to
  8 Dec 2026, with everything stopped since 6 Nov.

### Signing in

People sign in with their Microsoft work account (Entra ID): the sign-in page offers "Microsoft" once the
server has the app registration's client id, the one allowed directory and the registration's certificate.

- **The app registration.** `bash infra/live/entra.sh`, once, after the first `deploy.sh` has made the Key
  Vault. It registers "New Day ERP live sign-in" in the directory `az` is signed in to, which must be the
  subscription's, with the redirect address `https://api.live.newdayerp.com/signin-entra`. The server
  proves itself to Entra with a certificate, not a client secret: the script has Key Vault make it
  (`identity-entra-client`) and gives the registration only its public half, so no secret passes through
  the computer that runs the script. It prints `NEWDAY_ENTRA_CLIENT_ID` and `NEWDAY_ENTRA_TENANT_ID`: put
  both in `infra/.env` and run `deploy.sh`. The registration is multi-tenant because the server accepts
  only the multi-tenant authority and checks the directory itself.
- **The sign-in time (`auth_time`).** The ID token carries three optional claims: `email`, `xms_edov` and
  `auth_time`, the time the person signed in at Microsoft. The server uses that time for step-up and for
  the commands only a person signed in may run: filing a VAT return or an annual report, and reopening
  or hard-closing a fiscal year (#813, ADR 0063); creating or regenerating a payment file, confirming a
  bank import, setting a vendor's callback phone, recording the callback, confirming the bank account
  change and unarchiving a company (#859). Without it, everyone who signs in with Microsoft is
  refused those, and the server logs a warning (event 4622) once per directory. `entra.sh` gives a new
  registration the three claims and adds those an existing one lacks, so run it again on a registration
  made before #813, **before deploying a server with #813**. To check it, sign in with Microsoft and call
  `GET https://api.live.newdayerp.com/api/identity/me` with that sign-in's access token (the web app's
  requests carry it): `signedInAt` is the time of the sign-in, and `null` means the token had no `auth_time`.
- **Who gets in.** Only accounts that belong to that one directory pass the first check
  (`Identity:Entra:AllowedTenants`): a guest invited into it from another organisation signs in from
  their own directory and is refused. Of the directory's own accounts only members get in: the server
  knows a person by directory and object id, never by email, and a new person comes in by invitation.
  The first time, Microsoft asks the person to allow the app to sign
  them in and read their name and email. Where the directory does not let users give that consent, they
  see "Need admin approval" instead, and an administrator grants it once (Entra admin center > Enterprise
  applications > New Day ERP live sign-in > Permissions).
- **Deploying without the two ids** would switch Entra sign-in off for everyone. `deploy.sh` therefore
  refuses when the vault holds the certificate and `infra/.env` does not name the registration
  (`NEWDAY_ENTRA_OFF=1` in the environment says it is meant), and it refuses ids that do not belong
  together: a directory other than the subscription's, or a registration that does not hold the vault's
  certificate.
- **The certificate expires** two years after `entra.sh` made it; the script prints the day the
  registration stops accepting it, and Key Vault is set to mail the alert address 30 days before (see
  "The token certificates expire" below). Before that: `bash infra/live/entra.sh --rotate` makes a new
  certificate and adds it to the registration, which then accepts both. Wait half an hour (by Azure's
  documentation the environment reads a new Key Vault version within that time), then restart the
  server:
  `az containerapp revision restart --subscription $AZURE_SUBSCRIPTION_ID -g rg-newdayerp-live-ne -n server --revision <revision>`,
  the revision being what `az containerapp show ... -n server --query properties.latestRevisionName`
  prints. A sign-in that works proves nothing yet, because the old certificate is still accepted. So
  remove the old one from the registration (`az ad app credential list --id <client id> --cert` lists
  them, `az ad app credential delete --id <client id> --key-id <key id> --cert` removes one) and sign in
  with Microsoft straight away: if that is refused, the server still holds the old certificate, and
  restarting it again puts it right. Do it while you can reach Azure. None of this is tried here yet.
- **The first attempt's certificate.** `entra.sh` first ran against the vault of the Sweden Central
  attempt ("Stop and tear down" below), so the registration accepts that vault's certificate too, until
  9 Dec 2028. That vault was deleted with its group on 10 Dec 2026 and stays recoverable for 90 days,
  so the certificate's private half is out of use but not yet gone. Once signing in with Microsoft
  works here, remove it from the registration as after a rotation: of the two that `az ad app credential list --id <client id> --cert` shows, it is the one
  whose `customKeyIdentifier` is not the thumbprint of this vault's `identity-entra-client`
  (`az keyvault certificate show ... --query x509ThumbprintHex`). Then sign in again straight away.

**The first person.** A new environment has no member with a Microsoft account, so the seeded `admin@dev`
(Admin, every company) signs in with a password and invites that person. For that, deploy with
`passwordSignIn = true` in `infra/live/main.bicepparam` (committed: the image build refuses a checkout with
uncommitted changes). The password is generated at the
first deployment and kept only in Key Vault:

```
vault="$(az keyvault list --subscription $AZURE_SUBSCRIPTION_ID -g rg-newdayerp-live-ne --query "[0].name" -o tsv)"
az keyvault secret show --subscription $AZURE_SUBSCRIPTION_ID --vault-name "$vault" -n identity-dev-password-admin --query value -o tsv
```

(Reading needs a Key Vault data role on the vault, e.g. Key Vault Secrets User; `deploy.sh` gives the
person deploying Secrets Officer.) Then, in the web app as `admin@dev`: open the command palette (Ctrl+K),
choose "Invite person", and give the person's email, the day the invitation expires and, under Roles, one
line with the role `Admin` (spelled so; the form has no field for companies, and a role without them
covers every company); commit. The email must be the one the person's Entra
profile shows as their email, which is not always their sign-in name: an account without one sends no
email, and the sign-in is refused as not invited. Sign out, and sign in with "Microsoft" as that person:
the invitation is accepted at that sign-in, because the email matches and its domain is verified in the
directory. No email is sent here. `accountant@dev` is seeded too but has no password, so it cannot sign
in.

Then close that way in, in this order:

1. Set `passwordSignIn = false` and deploy.
2. Check that the invited person can still sign in with Microsoft and has the role `Admin` for every company.
   Better still, have a second such person: nothing in the product protects the last administrator.
3. Save again every schedule that runs as, or on behalf of, `admin@dev` or `accountant@dev` (the EU pack's
   `ecb-rates` does). A schedule runs as whoever saved it, and stops when that person is no longer a member;
   so do the MCP connections that act for them.
4. Revoke the memberships of `admin@dev` and `accountant@dev`. **This cannot be undone:** the seed leaves a
   revoked member revoked, so setting `passwordSignIn = true` later does not bring `admin@dev` back.

In our own `live` password sign-in was switched off, the schedule moved and both memberships revoked on
31 Dec 2026. The server registers its web and MCP clients at every start with password sign-in off too. What it no
longer does is refresh the dev tenant's seed: when a release adds commands to the seeded `Bookkeeping`
permission set, an administrator adds them (`Admin` has everything and is not affected).

MCP clients connect to `https://api.live.newdayerp.com/mcp` (client id `newday-mcp`), sign in the same
way and approve the consent page.

To let only known addresses reach the sign-in page and the API, set `allowedIpRanges` in
`infra/live/main.bicepparam` (CIDR ranges) and deploy. Three things then change: claude.ai's hosted MCP
connector cannot reach the server (a local MCP client still can); `release.sh` must run from an allowed
address, or its health check fails; and the managed certificates may stop renewing, because Azure asks
that the apps stay reachable from the certificate authority (DigiCert) for renewal, about every six
months. Whether that holds for these CNAME-validated certificates is not tested: with an allow-list,
watch the expiry dates, and lift the list for the renewal if it does not happen by itself.

Known weaknesses of running on the dev tenant, accepted until the product can run a real tenant:

- While password sign-in is on (a new environment, before its first person is in), `admin@dev` has one factor, a password of 32 random characters: no second
  factor, no lockout. People who sign in through Entra are under their directory's own rules (second
  factor, conditional access).
- While password sign-in is on, the dev tenant is seeded, and then the web client also accepts the local redirect addresses
  (`http://localhost:5173/signin-callback` and the AppHost's), so a program on the signed-in person's own
  computer could run the sign-in flow as the web app (`NewDayIdentity.WebRedirectUrisOf`).
- Tenant, user and client ids are the fixed development ones. They are identifiers, not secrets; the
  signing and encryption certificates are this environment's own.

### A server with modules of your own

For a hoster who builds the server with trusted modules besides the shipped ones
([Server](../docs/system/components/Server.md), "A server with modules of your own"). All of it is lines in
`infra/.env`, so no hoster's settings are in this repository, and `deploy.sh` puts them back at every deployment. A
setting made by hand on the running server is lost at the next one. Without these lines the environment is as before.

```
NEWDAY_REQUIRED_CHANNELS=ee-operator
NEWDAY_SERVER_SETTING__Example__Environment=test
NEWDAY_SERVER_SECRET__Example__ApiToken=example-api-token
NEWDAY_SERVER_DOCKERFILE=../src/Example.Server/Dockerfile
NEWDAY_SERVER_CONTEXT=..
```

- **`NEWDAY_REQUIRED_CHANNELS`**: codes of e-invoice channels, separated by commas. The server and the job `migrate`
  get it as `EInvoicing__RequiredChannels`. The server does not start without a connection for each, and `migrate`
  refuses an image without a module that connects them before it opens the database. `release.sh` then shows the
  migration's message and stops: no server is stopped or rolled (with `--stop-old-server` the old one is stopped
  already, and the script says how to go back). Azure shows a job's log only while the job runs, so the message may
  come from Log Analytics, some minutes later; that needs `az extension add --name log-analytics`. Without it the
  script names the required channels and the image.
- **`NEWDAY_SERVER_SETTING__<setting>=<value>`**: one line for each setting of the server, with `__` between the
  parts of its name. The value can be read in the deployment history, so no secret belongs here.
- **`NEWDAY_SERVER_SECRET__<setting>=<name>`**: a setting whose value is a secret of the environment's Key Vault, by
  its name there (small letters, digits, hyphens). Make the secret first, with the value in a file:
  `az keyvault secret set --vault-name <vault> -n example-api-token --file <file> --encoding utf-8 -o none`. The
  server's identity gets the right to read that one secret. The first deployment with it may fail because the right has
  not spread yet; run it again ("Deploy or update" below). The secret that Key Vault keeps for a certificate is not in
  the list that `deploy.sh` reads, so it says that such a secret is missing: make a secret of its own for the setting.
- **`NEWDAY_SERVER_DOCKERFILE`** and **`NEWDAY_SERVER_CONTEXT`**, both or neither: `build-images.sh` builds the server
  from them, and the web app from this repository as always. Full paths, or paths from the root of this checkout, as
  above where it is a submodule of your repository. Your repository must be exactly a commit too, submodules included.
  Files that git ignores are not looked at, so keep them out of the image with a `.dockerignore` (`infra/.env` too).

`deploy.sh` refuses, before anything reaches Azure, a setting that the template makes itself (also a part of one, or
another item of its lists), a secret that belongs to the environment itself, a setting that by its name is a secret
(all of `Secrets__` and `ConnectionStrings__`, and names with a word such as `Key`), a name given twice, and a variable
in the environment with one of these prefixes that the file does not say the same way. It also refuses to take away a
required channel or a secret reference that the running server has and `infra/.env` does not name, as on another
computer; `NEWDAY_SETTINGS_OFF=1` allows it. For a plain setting that nobody names **it only warns**, with the name.
Taking away a line of a secret takes the setting from the server but not the right to read the
secret: delete that role assignment, or the secret, by hand.

**The first time**, in this order, because `deploy.sh` gives the settings to the image that runs before it releases the
new one:

1. Make the secrets. Write every line except `NEWDAY_REQUIRED_CHANNELS`.
2. `build-images.sh <tag>`, then `SERVER_IMAGE=<server-image> WEB_IMAGE=<web-image> bash infra/live/deploy.sh`.
3. Add `NEWDAY_REQUIRED_CHANNELS` and run `bash infra/live/deploy.sh` without images. It first runs `migrate` with the
   image that runs now, which refuses if that has no such module; the server is untouched then.

`deploy.sh` refuses a new requirement together with a new image and says the same. From then on a release is
`build-images.sh` and `release.sh` as for everybody: it changes images only, and the settings stay.

`migrate` checks that the build has the module, not that it is configured. If the connection does not count (`local`; or
`test` with `EInvoicing__AllowLive=true`), the new revision does not start in step 3 and the release fails with "the
newest revision is not the ready one". Correct the settings and deploy again.

**A server that must send e-invoices by itself needs `serverMinReplicas = 1`** in `main.bicepparam`. With the default 0
it sleeps when nobody uses it: it sends what is waiting only while it is awake, and asks for received e-invoices only
then, in the worst case once a night. 1 costs more ("Sleeping and waking" below).

Tested without Azure (`tools/test-live-own-server.sh`, `tools/test-release-required-channels.sh`), the template with
`bicep snapshot`. Not deployed yet.

### What `infra/live` creates

Everything is in `rg-newdayerp-live-ne` (North Europe), apart from the DNS records in `rg-newdayerp-shared`:
Log Analytics (30 days, 1 GB/day cap), Key Vault (RBAC, purge protection), a storage account (ZRS) with two
file shares, a Recovery Services vault that backs the shares up, the Container Apps environment
`cae-newdayerp-live` (consumption), a container registry (ACR Basic, separate from dev's), one managed
identity per workload, PostgreSQL, the container apps `server`, `web` and `gotenberg`, the jobs `migrate`,
`dbinit`, `check-new-projections` and `rebuild-projections` (the last two with `migrate`'s identity),
managed certificates and a monthly budget; with `privateNetwork`, also a virtual network and a private DNS
zone.

The region and the group's name are `location` and `resourceGroupName` in `main.bicepparam`, and the
scripts read them from that file too (`infra/live/place.sh`), so they are said once. Both are fixed once
the environment is deployed: nothing moves between regions.

- **Database.** PostgreSQL 17 Flexible Server `psql-newdayerp-live`: Burstable B1ms, 32 GB with autogrow,
  35 days of point-in-time restore, patching from Saturday 22:00 UTC (Sunday 00:00 or 01:00 in Tallinn).
  Always on. Two databases: `newday` (the books and the identity store) and `newday_keys` (the
  personal-data key store). B1ms allows 50 connections, 35 of them for the apps; the server holds about
  14 when idle, and during most releases two server processes overlap for a short time. If
  `53300 too many clients` ever shows in the logs, set `postgresSku = 'Standard_B2s'` in
  `main.bicepparam` and deploy (a restart of about a minute, about 39 more a month: B2s is 52.6 in North
  Europe).
- **If Azure refuses the Burstable size.** This is why live is in North Europe. In November Azure refused
  B1ms and B2s in Sweden Central for this subscription (`SkuNotAvailable`; a support request is open, see
  dev above). In December the list of sizes showed them as offered, but only a deployment proves it: on
  9 Dec 2026 the deployment of B1ms there was refused twice, twenty minutes apart, with
  `RegionalAllocationFailed` ("We do not have sufficient capacity for the requested compute size in this
  region"), and so was a server in each of the other two zones. Villem then chose North Europe, where a
  throwaway server of that size was granted the same day, in zone 1, the zone the template names. A
  refusal stops the deployment at the database
  and harms nothing; everything before it (vault, registry with the images, storage and its backup, the
  apps' environment) stays and the next run goes on from there. Should it happen again, the choices are
  to wait and run again, another size, a General Purpose server at several times the price, or to build
  the whole environment in another region: a new `location` and a new `resourceGroupName` in
  `main.bicepparam`, because the vault's name comes from the group's and is held for 90 days after a
  delete. Villem decides.
- **Database roles.** The admin login `newday_owner` owns the tables and runs migrations (job `migrate`:
  `dotnet NewDay.Server.dll migrate`); the server runs as `newday_app`, which the job creates and grants
  rows only in `newday` (no table ownership, no temporary tables, so it cannot disable the append-only
  triggers). The `migrate` mode knows only the tenant database, so the job `dbinit` (psql from the
  PostgreSQL image) gives `newday_app` its rights in `newday_keys`, where it creates and owns its one
  table (#666 moves this into `migrate`; the job then goes). The owner role cannot read that table: a
  logical dump of `newday_keys` runs as `newday_app`. Passwords: Key Vault `db-owner-password`,
  `db-app-password`.
- **Apps.** `server` (0.5 vCPU / 1 GiB), `web` (0.25 / 0.5) and `gotenberg` (0.5 / 1; reachable only
  from the other apps, JavaScript off, Chromium may load only the request's own files, as locally). Each
  has at most one replica: the server's workers and the erasure log expect one writer. Secrets are Key
  Vault references, each readable only by the identity that needs it. All images are deployed by digest:
  ours as `build-images.sh` prints them, the third-party ones (Gotenberg 8, PostgreSQL 17 for `dbinit`)
  copied into the live registry once.
- **Files outside the database.** Two Azure Files shares mounted into `server`: `blobs` at `/data/blobs`
  (`Storage:BlobRoot`: attachments, rendered PDFs, statement files, e-invoice XML) and `erasure-log` at
  `/data/erasure-log` (`PersonalData:ErasureLogDirectory`). The erasure log must never be removed,
  emptied or replaced by an older copy: the kernel then refuses every call.
- **Backup of the files.** Azure Backup takes a snapshot of both shares every day at 02:00 UTC and keeps
  30 days (vault `rsv-newdayerp-live`): a file deleted or overwritten inside a share can be brought back.
  The snapshots are kept in the same storage account, so this does not guard against losing the account
  (it is zone-redundant and has a delete lock). `deploy.sh` registers the shares once: a later run
  deploys the backup again only when a share is not protected, and stops if one still is not afterwards.
  Registering shares that are already protected fails now and then ("Another operation is in progress on
  the selected item": one repeat of three on 9 Dec 2026, with no harm to the protection). After a change
  to the backup's own template (its policy), run `BACKUP_FILES=1 bash infra/live/deploy.sh`, and run it
  again if it meets that error.
- **Sleeping and waking.** The apps scale to zero when nobody uses them; the first request after a pause
  takes several seconds. A sleeping server runs no schedules, so a scale rule keeps one replica up from
  03:00 to 03:20 (Europe/Tallinn) every night: daily work (exchange rates, recurring journals,
  maintenance) is then at most a day late. The scheduler runs only the latest occurrence when several
  are due, so a schedule more frequent than daily, and a server that must send e-invoices by itself, need
  `serverMinReplicas = 1` in `main.bicepparam`
  (always on, about 12–35 more a month). The first PDF after a pause waits for Gotenberg to start; the
  renderer gives it two attempts of 30 seconds and records the document as failed after that. How long
  the start takes is not measured yet: check it after the first deployment.
- **Protection.** Delete locks on the database server and the storage account; a deleted file share can
  be brought back for 14 days; the Key Vault cannot be purged for 90 days.
- **Budget.** 60 (billing currency) a month on the group: email at 50%, 80% and 100% actual and at 100%
  forecast, to `NEWDAY_ALERT_EMAIL` (`infra/.env`). Alerts only: nothing stops the books by
  itself. With `privateNetwork`, the load balancer and the public address are billed in Azure's own
  group, outside this budget.

### What does not work yet

Product work, not infrastructure; each is the same on any host:

- **Outgoing email.** No SMTP server is configured, so email requests stay "requested" and nothing is
  sent. They would all be sent the moment SMTP is configured: look at the queue first.
- **E-invoices.** This repository has no real operator channel (a hoster can add one: "A server with modules of your
  own" above). Without one, sends are recorded as failed
  (`e-invoice.channel-unavailable`) and nothing is received. With one: no e-invoice may be
  pending when its environment changes (test to live, or back); how to see that is in step 2 of "Bring a
  database in from elsewhere".
- **Electronic tax filing.** There is no real channel to the tax authority; a filing through it is
  recorded as failed. The local fakes of both are left off on purpose: they would pretend.
- **Inbound mail.** The provider is in-memory in every environment; company inbox addresses are made at
  `in.localhost` (`Inbox:Domain` is unset).
- **Sign-in sessions** end whenever the server restarts or wakes (the Data Protection key ring is not
  persisted): people sign in again. Tokens of the web app and of MCP clients
  survive (refresh tokens, 30 days).
- **Backups outside Azure.** Point-in-time restore (database) and the daily snapshots (files) are the
  only backups, and both live in this subscription and region; there is no copy anywhere else yet (#45).
- **Erased keys in backups.** The key store shares the server, so an erased key stays in the server's
  backups for up to 35 days.
- **The token certificates expire** 24 months after the first deployment and nothing renews them. Key
  Vault is set to mail the alert address 30 days before: `deploy.sh` makes that address the vault's
  certificate contact. That such a mail arrives is Azure's documentation, not something seen here, so
  note the date as well. Before that date, create a new version of
  `identity-signing` and `identity-encryption` in Key Vault and restart the server; everyone signs in
  again. Note the date when the environment is first deployed.

### Cost estimate

North Europe list prices on 9 Dec 2026, USD a month, with `privateNetwork = false`. The database, its
storage, the registry and the backup's protected instance were looked up for North Europe; the last two
lines are the estimates made for Sweden Central:

| Item | Estimate |
| --- | --- |
| PostgreSQL B1ms, always on (730 h at 0.018) | 13.1 |
| PostgreSQL storage, 32 GB | ~4 |
| Container registry Basic | 5 |
| Backup of the file shares (the storage account is one protected instance: 60% of 5 while under 250 GB; plus snapshots) | ~3–4 |
| Container Apps `server`, `web`, `gotenberg`, jobs (asleep when unused; the free grant covers light use) | 0–3 |
| Azure Files, Log Analytics (first 5 GB a month free), Key Vault | ~1–2 |
| **Total** | **~26–31** |

With `privateNetwork = true`: about 21 more (load balancer about 18, by dev's bill in Sweden Central;
public address about 3.7), so about 47–52.

### Deploy or update (idempotent)

```
bash infra/live/deploy.sh
```

Needs `infra/.env` (the subscription, the alert address and, for Entra sign-in, the two ids `entra.sh`
prints; "Your own identifiers" above), Owner on the subscription (it assigns roles), `az`, bash 4.4 or
newer (macOS brings 3.2: `brew install bash`), `openssl`, and Docker only when no image is deployed yet
(then run it from a clean checkout of a commit that passed CI on `main`: uncommitted changes and files git
does not know are refused, `main.bicepparam` included) or when the registry cannot fetch a third-party
image itself (below). It deploys the base, creates any missing secret and certificate in Key Vault (never
printed), imports the third-party images, deploys the rest with the images that the apps have (or
`SERVER_IMAGE`/`WEB_IMAGE`), and runs `release.sh` (migrations, key database rights, the question about new
projections, rollout, health check). On the very first deployment the database and the jobs are created and
migrated before the server is: the server cannot start without its role and tables. Lasting choices
(`location`, `resourceGroupName`, `privateNetwork`, `postgresSku`, `postgresServerName`,
`serverMinReplicas`, `allowedIpRanges`) go in `main.bicepparam`.

A deployment that first gives the server a secret (the very first one, or the one that turns Entra sign-in
on) grants the right to read it in the same step, and Azure may ask for the secret before the grant has
spread. If it fails on reading a Key Vault secret, run `deploy.sh` again.

The two third-party images (Gotenberg, and PostgreSQL for the `dbinit` job) are copied into the live
registry once. The registry fetches them itself, but Docker Hub often refuses Azure's addresses, which
share one anonymous allowance ("429 Too Many Requests"; it happened for one of the two on 9 Dec 2026, and
Amazon's public mirror refused the same way). `deploy.sh` then copies the image through Docker on the
computer it runs on, so that deployment needs Docker as well. Such a copy holds the `linux/amd64` image
only, where an import holds every platform's, so its digest is that image's own and not the one Docker Hub
shows for the tag. The script looks for the tag, not just the repository, so a copy that was interrupted
is made again.

A new version, from a clean checkout of a commit that passed CI on `main`:

```
bash infra/live/build-images.sh <tag>            # prints the server image, then the web image (by digest)
bash infra/live/release.sh <server-image> <web-image>
```

`release.sh` prints the time just before it migrates: the point to restore to if the release goes wrong.
It fails unless the new revisions are the ones running. When a job fails it shows the job's log, and waits up to five
minutes for it. It needs bash 4.4 or newer and the `containerapp`
extension of `az` (`az extension add --name containerapp`), and says so when one is missing.

Run one release at a time, `deploy.sh` included. The scripts do not look for another run, and two at once would
stop each other's server.

The first release after #826 goes through `deploy.sh` instead of `release.sh`, because it creates the two jobs
that a release needs since then ("New projections" below):

```
SERVER_IMAGE=<server-image> WEB_IMAGE=<web-image> bash infra/live/deploy.sh
```

Without the two images `deploy.sh` keeps those that the apps have. That is no new version, and both scripts
say so.

### New projections

The server keeps tables that are computed from the books (projections and list indexes). When a version adds
one, its first start builds it, once. What an old server saves after that is missing from it, and nothing
notices (#826). Most versions add none, and then the old server answers until the new one is ready. So after
the migration `release.sh` asks the new version what its first start would build, with the job
`check-new-projections`:

| Answer | What `release.sh` does |
| --- | --- |
| Nothing | Rolls over without interruption |
| Names | Prints them, stops the old server, waits until it is gone (that can take five minutes) and starts the new one. The API does not answer in between; how long that takes is not measured yet |
| It cannot tell | Ends there, with nothing stopped or rolled |

Once the new server answers, every release checks two more things. If one is wrong, or the script cannot tell,
the release fails and says what to do. The new server goes on answering meanwhile.

- **Nothing is left to build.** The script asks the new version again. If something is left, an old server has
  started after the new one and removed it.
- **No old server runs.** The new revision must be the only active one. Azure deactivates an old one by itself
  when the script did not stop it, and gets five minutes for that. When one stays active, the way on depends on
  what may be missing: `--stop-old-server` (below) if the new version built nothing, and otherwise the rebuild
  by hand (also below).

The job signs in as the server's role and only reads. `deploy.sh` creates it, so the first release that asks
goes through `deploy.sh` with the new images ("Deploy or update" above).

**It cannot tell** when the job fails or its whole answer cannot be read from its log; the script prints what
it could read. The database is migrated by then, and if that raised its schema, the old server cannot start
again after it next sleeps. So do not leave it there: run the release again, or run it without the question.
It then always stops the old server first, before the migration:

```
bash infra/live/release.sh --stop-old-server <server-image> <web-image>
```

Use this option also for a version that removes a projection, and for going back to an older version: the
question does not see those (#877). And use it for a version whose migration fills a table from the books:
otherwise the old server still saves while that runs, and the table can miss it (#877 names the tables). An
image from before #826 cannot answer the question that comes at the end; with this option the script then only
warns.

While the old server is stopped, `server` is in multiple revision mode: in single mode Azure starts the old
revision again when the new version is rolled out, until the new one is ready. The script sets single mode again
at its end, and the next release does so after a run that ended early. After a run that failed with the old server
stopped, run `release.sh` again and **not** `deploy.sh`: that sets single mode at its beginning, so the old server
may start again before a new one is ready, and what it saves is then missing from the new projections.

**A release that fails or is interrupted after the old server stopped** leaves the books without a server
until one runs again. The script then prints both ways out, also after Ctrl-C. The one to try first comes first:
going on, or going back when the migration did not succeed.

- **Go on**: put right what failed and run the same release again. Every step can be repeated, and a server of
  the new version that already runs is not stopped. If the script says that the live apps are stopped, start
  `server` first ("Stop and tear down" below).
- **Go back**: `release.sh --stop-old-server` with the two images that ran before; the script prints them. The
  older version's migration refuses a database whose schema is already newer. Then only going on helps, or
  a restore ("Restore" below).

**When the script names the rebuild, do that before you run the release again** ("Building everything again by
hand" below). It names it when an old server ran beside the new one. The next run cannot see that: it looks only
at what runs then, so it would end well and the projections would still miss what the old server saved. A run that
was interrupted looks for an old server once more before it ends, which takes some seconds. When it cannot tell, or
could say nothing at all, for example because the computer went down, look yourself with the first command there.

Keep what the first run printed. Its restore point and its two images are the ones that count, because a later
run sees what the first one left.

**When the first build takes longer than two minutes.** Azure gives a new server 120 seconds to answer (the
startup probe in `infra/live/app.bicep`), and the first build happens within them. A server that needs longer
is ended and started again, and its build begins again too. The release then ends with "the newest revision is
not the ready one", and nothing answers. The job `rebuild-projections` makes the same build and has an hour
for it. So take the steps below, whose first block gives the job the new image, and then run the same release
again. The job may refuse, because the database still keeps projections that the new version no longer has.
Here that is expected, so allow it, as described there.

**Building everything again by hand.** If an old server did save something beside a new one, the job
`rebuild-projections` builds every projection and list index again from the books. A run that fails leaves
nothing half built. Nothing else may write meanwhile (the erasure log expects one writer too), so `server` is
stopped for it. First deactivate an old revision that is active: otherwise it starts again together with
`server`. The first command shows the active ones, each with its time and its image; only the one with the new
version's image stays.

```
rg=rg-newdayerp-live-ne
az_() { az "$@" --subscription "$AZURE_SUBSCRIPTION_ID"; }
server() { az rest --method post --url "https://management.azure.com/subscriptions/$AZURE_SUBSCRIPTION_ID/resourceGroups/$rg/providers/Microsoft.App/containerApps/server/$1?api-version=2024-03-01"; }

az_ containerapp revision list -n server -g $rg -o tsv --query "[].[name, properties.createdTime, properties.template.containers[0].image]"
az_ containerapp revision deactivate -n server -g $rg --revision <old-revision> -o none    # only if one is active
image="$(az_ containerapp show -n server -g $rg --query "properties.template.containers[0].image" -o tsv)"
az_ containerapp job update -n rebuild-projections -g $rg --image "$image" -o none    # the server's newest image
server stop
az_ containerapp show -n server -g $rg --query properties.runningStatus -o tsv    # repeat until it says Stopped
```

Then the rebuild. Repeat its last line until it says `Succeeded` or `Failed`:

```
run="$(az_ containerapp job start -n rebuild-projections -g $rg --query name -o tsv)"
az_ containerapp job execution show -n rebuild-projections -g $rg --job-execution-name "$run" --query properties.status -o tsv
```

What it said is in Log Analytics after some minutes:

```
workspace="$(az_ containerapp env show -n cae-newdayerp-live -g $rg --query properties.appLogsConfiguration.logAnalyticsConfiguration.customerId -o tsv)"
az_ monitor log-analytics query --workspace "$workspace" --query "[].Log_s" -o tsv \
  --analytics-query "ContainerAppConsoleLogs_CL | where ContainerGroupName_s startswith '$run' | order by _timestamp_d asc"
```

- **It refuses** when the database keeps projections that the job's version does not know, because it would
  delete them. As a rule the job then has an older image than the server, so give it the right one. Only when
  the job's version is the newer one and no longer has them, allow it with the names that it printed, and run
  it again:
  `az_ containerapp job update -n rebuild-projections -g $rg --set-env-vars "RebuildProjections__Forget=<names>" -o none`.
  Afterwards take the setting away: the same command with `--remove-env-vars RebuildProjections__Forget`.
- **It warns** when somebody else is signed in as the server's role, and goes on: a server may still run. What
  an older one saves after the rebuild is missing again. Then stop that server and run the job once more.

Then run `server start`, also after `Failed`.

**live may need this once.** Its release of 16 December 2026 was made with the script from before #826, so what
the old server saved meanwhile may be missing. One run after the next release settles it, on Villem's word
only (#893).

**Tried on dev on 30 Dec 2026**, on Villem's word: the question, the stop, the rollout and the rebuild worked, from
the version that live ran to the new one. The update started the old revision again (point 4 below), and
`release.sh` has used multiple revision mode since. dev's own database was from before #51 and cannot be migrated, so
the trial used a second, empty one. The scripts' logic is tested against a fake `az`
(`tools/test-release-projections.sh`, `tools/test-release-projection-steps.sh`). `release.sh` itself, with the two
modes, has not run on Azure yet; its steps have, by hand. The live template with the two jobs compiles, and has not
been deployed yet. To try it again: dev's template has no such job (#877), so it is made by hand and removed
afterwards. dev's apps and its database must run ("Cost guard" and "Office hours" above say how to start them). In bash, from a
checkout of the version to try, one step at a time:

```
az bicep build -f infra/live/main.bicep --stdout > /dev/null && echo "the template compiles"

export MSYS_NO_PATHCONV=1                               # Git Bash on Windows: keep /subscriptions/... as it is
rg=rg-newdayerp-dev sub="$AZURE_SUBSCRIPTION_ID"
az_() { az "$@" --subscription "$sub"; }
bash infra/dev/build-images.sh <tag>                    # prints the server image, then the web image
server_image=<server-image> web_image=<web-image>
az_ containerapp job update -n migrate -g $rg --image "$server_image" -o none
az_ containerapp job start -n migrate -g $rg -o none    # wait until it has succeeded

identity="$(az_ identity show -n id-newdayerp-dev-migrate -g $rg --query id -o tsv)"
vault="$(az_ keyvault list -g $rg --query "[0].name" -o tsv)"
database="$(az_ containerapp show -n server -g $rg --query "properties.template.containers[0].env[?name=='ConnectionStrings__newday'].value | [0]" -o tsv)"
az_ containerapp job create -n check-new-projections -g $rg --environment cae-newdayerp-dev \
  --trigger-type Manual --parallelism 1 --replica-completion-count 1 --replica-retry-limit 0 --replica-timeout 600 \
  --image "$server_image" --args check-new-projections --cpu 0.5 --memory 1Gi \
  --mi-user-assigned "$identity" --registry-identity "$identity" --registry-server "${server_image%%/*}" \
  --secrets "db-app-password=keyvaultref:https://$vault.vault.azure.net/secrets/db-app-password,identityref:$identity" \
  --env-vars ASPNETCORE_ENVIRONMENT=Staging "ConnectionStrings__newday=$database" \
    PGPASSWORD=secretref:db-app-password CheckNewProjections__HoldSeconds=60 -o none

# The steps of release.sh themselves, on dev:
keep="" worked=""
on_signal_exit() { :; }
eval "$(sed -nE '/^(no_job|server_revisions|old_server_revisions|stop_old_server|ask_image|new_projections|projection_answer)\(\)/,/^}/p' infra/live/release.sh)"
ready() { az_ containerapp show -n server -g $rg --query properties.latestReadyRevisionName -o tsv; }

new_projections "$server_image"; echo "answer $?"
ready; server_revisions                                 # a revision: its name, whether it is active, replicas, image
stop_old_server; echo "stopped $?"
az_ containerapp show -n server -g $rg --query properties.runningStatus -o tsv
bash infra/dev/release.sh "$server_image" "$web_image" &
while kill -0 $! 2>/dev/null; do ready; server_revisions; sleep 10; done; wait $!; echo "released $?"
new_projections "$server_image"; echo "answer $?"
stop_old_server; echo "stopped $?"                      # the new one now: dev's images are named by a tag
az_ containerapp revision activate -n server -g $rg --revision <the revision it just deactivated> -o none
curl --max-time 60 https://api.dev.newdayerp.com/health # repeat until it answers

# A new revision while the old one runs, as in most releases; then the setting is taken away again:
az_ containerapp update -n server -g $rg --set-env-vars TRY_826=1 -o none
ready; server_revisions                                 # repeat until only the new one is True: how long does it take?
az_ containerapp update -n server -g $rg --remove-env-vars TRY_826 -o none

az_ containerapp job delete -n check-new-projections -g $rg --yes
```

Then the rebuild, in the same shell. These commands worked on 30 Dec 2026. The job is made as
`infra/live/apps.bicep` makes `rebuild-projections`, through Azure's API, because `az containerapp job create` has
no option for a volume. dev's server keeps no erasure log, so an empty share takes the place of live's. That leaves
dev's database as it was: a rebuild with an empty log records nothing about it, so the server starts without the
log afterwards. The share goes into the storage account that also holds `pgdata`. That one is dev's database: leave
it alone.

```
server() { az rest --method post -o none --url "https://management.azure.com/subscriptions/$sub/resourceGroups/$rg/providers/Microsoft.App/containerApps/server/$1?api-version=2024-03-01"; }
account="$(az_ containerapp env storage show -n cae-newdayerp-dev -g $rg --storage-name pgdata --query properties.azureFile.accountName -o tsv)"
environment="$(az_ containerapp env show -n cae-newdayerp-dev -g $rg --query id -o tsv)"
location="$(az_ containerapp env show -n cae-newdayerp-dev -g $rg --query location -o tsv)"

# An empty share, known to the environment as try-826:
az_ storage share-rm create -g $rg --storage-account "$account" -n try-826 --quota 1 -o none
az_ containerapp env storage set -n cae-newdayerp-dev -g $rg --storage-name try-826 --access-mode ReadWrite \
  --azure-file-account-name "$account" --azure-file-share-name try-826 \
  --azure-file-account-key "$(az_ storage account keys list -g $rg -n "$account" --query "[0].value" -o tsv)" -o none

az rest --method put --body @- -o none --url "https://management.azure.com/subscriptions/$sub/resourceGroups/$rg/providers/Microsoft.App/jobs/rebuild-projections?api-version=2024-03-01" <<JSON
{
  "location": "$location",
  "identity": { "type": "UserAssigned", "userAssignedIdentities": { "$identity": {} } },
  "properties": {
    "environmentId": "$environment",
    "workloadProfileName": "Consumption",
    "configuration": {
      "triggerType": "Manual",
      "manualTriggerConfig": { "parallelism": 1, "replicaCompletionCount": 1 },
      "replicaTimeout": 3600,
      "replicaRetryLimit": 0,
      "registries": [ { "server": "${server_image%%/*}", "identity": "$identity" } ],
      "secrets": [ {
        "name": "db-app-password", "keyVaultUrl": "https://$vault.vault.azure.net/secrets/db-app-password", "identity": "$identity"
      } ]
    },
    "template": {
      "containers": [ {
        "name": "rebuild-projections",
        "image": "$server_image",
        "args": [ "rebuild-projections" ],
        "resources": { "cpu": 1.0, "memory": "2Gi" },
        "env": [
          { "name": "ASPNETCORE_ENVIRONMENT", "value": "Staging" },
          { "name": "ConnectionStrings__newday", "value": "$database" },
          { "name": "PGPASSWORD", "secretRef": "db-app-password" },
          { "name": "PersonalData__ErasureLogDirectory", "value": "/data/erasure-log" }
        ],
        "volumeMounts": [ { "volumeName": "erasure-log", "mountPath": "/data/erasure-log" } ]
      } ],
      "volumes": [ {
        "name": "erasure-log",
        "storageType": "AzureFile",
        "storageName": "try-826",
        "mountOptions": "uid=1654,gid=1654,dir_mode=0700,file_mode=0600,nobrl,mfsymlinks,cache=strict"
      } ]
    }
  }
}
JSON
az_ containerapp job show -n rebuild-projections -g $rg --query properties.provisioningState -o tsv    # repeat until it says Succeeded

server stop
az_ containerapp show -n server -g $rg --query properties.runningStatus -o tsv          # repeat until it says Stopped
run="$(az_ containerapp job start -n rebuild-projections -g $rg --query name -o tsv)"
az_ containerapp job execution show -n rebuild-projections -g $rg --job-execution-name "$run" --query properties.status -o tsv    # repeat until it says Succeeded (or Failed)
server start                                            # also after Failed
curl --max-time 60 https://api.dev.newdayerp.com/health # repeat until it answers

az_ containerapp job delete -n rebuild-projections -g $rg --yes
az_ containerapp env storage remove -n cae-newdayerp-dev -g $rg --storage-name try-826 --yes
az_ storage share-rm delete -g $rg --storage-account "$account" -n try-826 --yes
```

After `Failed`, the job's log is in Log Analytics, as above, with `cae-newdayerp-dev` for the environment.

What all of it has to show, because the release and the rebuild rely on it and only Azure can tell:

1. The first question prints names and `answer 3`, when dev ran a version from before a new projection: the
   job's log can be read while the job runs, the answer is in it in one piece, and a job whose program ends
   with 3 counts as `Failed`. The second prints `answer 0`.
2. Both stops print `stopped 0`: the only active revision can be deactivated, the number of its replicas then
   falls to 0, and after that `replica list` gives an empty list for it and no error. The first of these may
   change one day: the portal does not allow it, and Microsoft has called it a bug that the command line does
   (microsoft/azure-container-apps#1345).
3. The app is not `Stopped` after that; otherwise `release.sh` would refuse to go on after a failure.
4. dev's own release then brings up the new version, although no revision was active. In single revision mode the
   update makes the old revision active again until the new one is ready (seen on 30 Dec 2026), so expect that here.
   `release.sh` for live therefore sets multiple mode before it stops the old server and single mode again at the
   end. By hand: `az_ containerapp revision set-mode -n server -g $rg --mode multiple` before the stop; then the old
   revision is `False` at every look, and still after `--mode single`.
5. `ready` gives the old revision until the new one is ready, also while no revision is active. A second run
   relies on it to tell which server worked last.
6. A deactivated revision answers again after `revision activate`. `release.sh` needs that to go back when the
   new version never came up.
7. When nothing is stopped, the old revision is `False` within five minutes after `ready` names the new one. If
   Azure takes longer, every release on live ends with "An old server runs beside the new one", although nothing
   is wrong.
8. The job with the share mounted ends with `Succeeded` while the server is stopped, and dev's server answers
   again after `server start`. This tries the settings of live's job. It does not show that the job reads a log
   with entries, because dev has none; the mount has the options with which live's server reads its own.

### Restore

**The database.** Point-in-time restore always makes a new server; the live one is left as it is:

```
az postgres flexible-server restore --subscription $AZURE_SUBSCRIPTION_ID -g rg-newdayerp-live-ne --zone 1 -n psql-newdayerp-live-restored --source-server psql-newdayerp-live --restore-time <UTC time, e.g. 2026-12-09T08:30:00Z>
```

The restored server has the same roles and passwords. To make it the one the books run on, set
`postgresServerName = 'psql-newdayerp-live-restored'` in `main.bicepparam` and run `deploy.sh`: the apps
and the jobs then point at it, and it gets its firewall rule and its delete lock. **Do not run
`deploy.sh` before that line is changed**: it would point everything back at the old server and migrate
it. The old server stays (locked) until someone removes it on purpose. None of this has been rehearsed
on Azure yet, and checking the restored data first is done by hand (#45). Leave the `erasure-log` share
as it is: the log may be newer than a restored database, never older.

**The files.** In the portal: Recovery Services vault `rsv-newdayerp-live` > Backup items > Azure
Storage (Azure Files) > the share > Restore (a whole share or single files, to the original or another
place). Not scripted. Never restore `erasure-log` over a newer one.

### Bring a database in from elsewhere

How the books came here from a laptop's stack on 10 Dec 2026. The product cannot move one company
(#699), so it is the whole database: every company in it, the people, and the attachment files. Done by
hand; there is no script (#45). Nothing below opens the database firewall (the delete lock on the server
would refuse removing the rule again): the work runs as a job inside the environment.

1. **Same schema on both sides.** `pg_dump --schema-only --no-owner --no-privileges` of the source and
   of live's `newday` must give the same tables, as they do when both run the same code. The restore
   brings the source's schema with it, and the live server image must be the one that fits it.
2. **Back up and rehearse at the source**: `tools/backup-local.sh`, then `tools/restore-local.sh` on
   the result (`docs/runbooks/local-backup.md`). Nothing may write to the source after the backup.
   **No e-invoice may be pending at that moment.** A send request says which environment it was asked
   in, and here it fails rather than going through another one (#925). But a posting that is marked to
   be sent automatically and not requested yet says none, so the server here would send it through its
   own connection, for example a test invoice to a real buyer; and a request from before #925 is
   recorded as failed. Look while the source's server still runs, a minute after the last
   posting: `SELECT count(*) FROM e_invoicing.send_wait` must give 0, and in every company the query
   `e-invoice.outbound-list` with the filter `status` = `requested` must give no rows. Neither shows a
   posted invoice that is marked to be sent and that the send loop has not come to. So see first that the
   loop has read the event log to its end; this must give 0 as well:

   ```sql
   SELECT count(*) FROM event e WHERE NOT EXISTS (
     SELECT 1 FROM subscriber_position p
     WHERE p.name = 'e-invoicing.send' AND (p.tx_id, p.position) >= (e.tx_id, e.position));
   ```

   It gives more when the loop is stuck or its server has no lease. The server's log then repeats 4902
   (sending failed) or 4918 (no lease to send), with the cause: put that right first.
3. **Stop `server`** ("Stop and tear down" below).
4. **Look at what live holds** before replacing it, and note the time now that nothing writes: it is the
   point to restore to ("Restore" above) if the move goes wrong.
5. **Restore both databases from inside the environment.** A temporary job with the PostgreSQL image of
   the `dbinit` job and the identity and the two Key Vault references of the `migrate` job, and a
   temporary Azure Files share that holds the two dumps, mounted through a temporary environment
   storage. In it: `pg_restore --clean --if-exists --no-owner --no-privileges --single-transaction
   --exit-on-error`, `newday` as the owner role and `newday_keys` as the app role, which owns its table
   there. One transaction each, so a failure leaves that database as it was. Do not load the backup's
   `globals.sql` (its roles are the source's), and do not load data only: the kernel's triggers would
   stamp new transaction ids on old events.
6. **The transaction counter needs no step by hand any more** (#430). Events, journal entries and the
   subscribers' cursors keep the source server's transaction ids, and a cursor lets through only events
   with a higher one: on a server whose counter is lower, new events would never reach the subscribers.
   The `migrate` job of step 7 moves the counter past the highest stored `tx_id` before anything else
   writes, up to `Database:MaxTransactionCatchUp` empty transactions (default 50 million, at most one
   billion); further behind it fails and changes nothing, and its message says what to do
   ([backup runbook](../docs/runbooks/local-backup.md#the-transaction-counter-after-a-restore-430)). Each
   id costs about 40-50 bytes of WAL (about 2 GB for 50 million) and the server runs roughly 200,000 a
   second on a laptop, slower on a burstable server; the job's `replicaTimeout` is 600 s, so for a large
   gap raise it for that run or advance the counter by hand first, as the runbook shows. An interrupted
   run keeps what it did, and running the job again converges. Do not start the server before the job
   has run. On 10 Dec, before this was automatic, the counter was already ahead (9610 against 8369) and
   was moved to 10001 by hand all the same.
7. **Run the `migrate` job, then `dbinit`**, as `release.sh` does: the restore drops the app role's
   rights in the schemas it recreates, and these two give them back.
8. **Copy the blob folder** to the root of the `blobs` share (`az storage file upload-batch`), all of
   it. Check the copy from a job that mounts the share: the list of files with their sizes must equal
   the source's (the backup's `blobs-list.txt` names them), and each content file
   (`sha256/<first two hex digits>/<hash>`) is named by its own SHA-256. The pinned files (`pins/<name>`)
   have no such name: for them the list and the sizes are the check.
9. **Leave `erasure-log` alone.** A source that never had an erasure log (a laptop's stack has none)
   brings no log head; the server then accepts the header-only log that is already on the share and
   records it at its first commit. That holds because the tenant is the same on both sides (the seeded
   dev tenant has a fixed id). A source that does have a log head needs its own log brought along,
   never an older one.
10. **Start `server`** and compare: the backup's `checks.sql` (row counts, a trial balance per company
    and account, the ledger sums) must give the same output on live as at backup time, and after the
    first new events the cursors in `subscriber_position` must have moved.
11. **Remove the temporary job, the environment storage and the share.** The dumps hold the books and
    the personal-data keys: delete the files, then the share.

What comes along besides the books: the source's sign-in clients and agents, and its tokens, which do
not validate here because the token keys differ. On 10 Dec that was the `newday-demo-data` client of a
development stack: it has no secret and gets a token only through a person's sign-in, and it is still
registered and active on live, because the server neither updates nor removes it outside Development
and Testing; whether to deactivate it is open (#668). People's passwords do not come along: they are
not in the database. The secret of a confidential client would, as a hash: look at the source's
clients first (the 10 Dec source had none; while `passwordSignIn` is on, the server removes its own service client,
`newday-dev-service`, at start-up when live has no secret for it; with it off, remove that client by hand). Every company of the source shows in the company list afterwards, and a
company cannot be archived yet (#699).

### Stop and tear down

Stop the apps (keeps everything): POST
`https://management.azure.com/subscriptions/$AZURE_SUBSCRIPTION_ID/resourceGroups/rg-newdayerp-live-ne/providers/Microsoft.App/containerApps/<name>/stop?api-version=2024-03-01`
with `az rest --method post --url ...` for `server`, `web` and `gotenberg` (`/start` to resume;
`release.sh` refuses while `server` is stopped). A stopped app cannot renew its managed certificate, so
do not leave them stopped for months. The database can be stopped with `az postgres flexible-server stop`,
but Azure starts it again after seven days; start it before running `deploy.sh`, which fails on a stopped
server.

Removing the environment deletes the books. Take a dump of both databases and a copy of both shares
first. There is no script for that yet (#45): run the dump as a job inside the environment, the way the
books were brought in ("Bring a database in from elsewhere" above, the other way round). With
`privateNetwork = false` your own address could also be added to the database firewall for the time of
the dump, but the delete lock on the server refuses removing the rule again: it goes with the server.
Then, in the vault `rsv-newdayerp-live`: stop the backup of both shares and delete the backup data, and
unregister the storage account (Backup infrastructure > Storage accounts). The vault keeps the deleted
items for 14 more days and cannot be deleted while it holds them; Azure refused turning that soft delete
off on the first attempt's vault (`BMSUserErrorDisablingSoftDeleteStateNotAllowed`), so plan on the wait:
deleting the group then removes everything else and fails on the vault, which stays behind in the
otherwise empty group; delete the vault and the group after the 14 days. Remove the
locks (the two named `live-data`, on the database
server and on the storage account, and the one Azure Backup put on the storage account), delete the
group `rg-newdayerp-live-ne`, delete the records `api.live`, `live`, `asuid.api.live` and `asuid.live` in
the zone, and delete the app registration "New Day ERP live sign-in" (`az ad app delete --id <client id>`).
The Key Vault stays soft-deleted for 90 days and cannot be purged sooner:
deploying the group again within that time needs `az keyvault recover` first.

**The first attempt.** live was first deployed as `rg-newdayerp-live` in Sweden Central, up to the
database that Azure refused (9 Dec 2026). It held no database, no apps and no books. On Villem's word
it was removed on 10 Dec 2026 (#668): everything in it is deleted except its Recovery Services vault,
which Azure keeps while it holds the soft-deleted backups of the two empty shares, until about 24 Dec
2026. **That vault has the same name as this environment's, `rsv-newdayerp-live`: only the resource
group tells them apart**, and the one in `rg-newdayerp-live-ne` holds the backups of the books' files.
So do nothing to it in the portal by name alone. After that date, delete the vault with its group
spelled out (`az backup vault delete -g rg-newdayerp-live -n rsv-newdayerp-live`) and then the empty
group `rg-newdayerp-live`, after looking at what the group holds. The DNS records and the app
registration were never part of that group and stay: this environment uses them. Its Key Vault is
deleted too but recoverable for 90 days; its certificate is still listed on the registration ("Signing
in" above).

## shared

`infra/shared/` creates `rg-newdayerp-shared` with the public DNS zone `newdayerp.com` (Azure DNS,
about 0.50/month). Registration stays at Zone.ee; the domain's nameservers point to Azure:
`ns1-02.azure-dns.com`, `ns2-02.azure-dns.net`, `ns3-02.azure-dns.org`, `ns4-02.azure-dns.info`.

Records in the zone protect the domain until we send mail: SPF `-all`, DMARC `p=reject`, null MX,
CAA for DigiCert and Let's Encrypt only, no wildcard certificates.

Name layout: `app` (web app), `api` (REST, webhooks), `mcp` (agents), `auth` (token issuer; must
never change), `in` (inbound mail), `*.dev` (dev environment), `live` and `*.live` (live environment),
`docs` (later). Tenants are chosen
after sign-in, not by subdomain. Each environment adds its own records.

```
az deployment sub create -l swedencentral -f infra/shared/main.bicep   --subscription $AZURE_SUBSCRIPTION_ID
```
