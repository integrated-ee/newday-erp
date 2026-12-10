using 'main.bicep'

param location = 'swedencentral'
param budgetAmount = 100
// The environment's own values come from the environment; deploy.sh loads them from infra/.env (infra/env.example).
param alertEmail = readEnvironmentVariable('NEWDAY_ALERT_EMAIL')
// deploy.sh overrides this with the first day of the current month.
param budgetStartDate = '2026-11-01'
// Service principal of the Entra app 'newdayerp-dev-deploy' (GitHub Actions, OIDC; no client secret).
// Empty: this deployment assigns no deployer rights; existing assignments stay.
param deployerPrincipalId = readEnvironmentVariable('NEWDAY_DEPLOYER_PRINCIPAL_ID', '')
