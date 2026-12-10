using 'main.bicep'

// Where the environment is. The scripts read these two lines as well (place.sh), so keep each on a line of
// its own, spelled like this. Both are fixed once the environment is deployed.
// Villem's decision (9 Dec 2026, #668): North Europe, not the design doc's Sweden Central, which had no
// Burstable PostgreSQL to give that day (infra/README.md, "If Azure refuses the Burstable size"). The first
// attempt was made as rg-newdayerp-live in Sweden Central, hence another name here.
param location = 'northeurope'
param resourceGroupName = 'rg-newdayerp-live-ne'
param budgetAmount = 60
// The environment's own values come from the environment; deploy.sh loads them from infra/.env (infra/env.example).
param alertEmail = readEnvironmentVariable('NEWDAY_ALERT_EMAIL')
// Entra sign-in: the app registration (infra/live/entra.sh) and the one directory whose users may sign in.
// Both empty leaves it off.
param entraClientId = readEnvironmentVariable('NEWDAY_ENTRA_CLIENT_ID', '')
param entraTenantId = readEnvironmentVariable('NEWDAY_ENTRA_TENANT_ID', '')
// deploy.sh overrides this with the first day of the current month.
param budgetStartDate = '2026-12-01'

// Villem's decision (9 Dec 2026, PR #672): no private network. The database admits Azure addresses only,
// over TLS, and the environment costs about 26-31 USD a month (28-33 by that day's estimate, made for
// Sweden Central); `true` would cost about 21 more and leave the database without a public endpoint. It
// cannot be changed after the first deployment without building the environment again (infra/README.md,
// "Private network or not").
param privateNetwork = false
