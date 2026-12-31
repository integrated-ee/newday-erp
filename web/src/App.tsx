import { lazy, Suspense, useMemo, useState, type ReactNode } from 'react';
import { createBrowserRouter, createRoutesFromElements, Route, RouterProvider } from 'react-router';
import { DevAuthService, OidcAuthService, type AuthService } from './auth/auth';
import { AuthCallback, AuthProvider, RequireAuth, RouteError, SignInPage, SignOutPage } from './auth/AuthProvider';
import type { AppConfig } from './config';
import { I18nProvider } from './i18n';
import { AppFrame } from './shell/AppFrame';
import { CommandPage, HomePage, NotFoundPage, RecordActionPage, RecordPage, ViewPage } from './shell/pages';
import { WidgetCatalogPage } from './shell/WidgetCatalogPage';
import { SessionProvider } from './shell/session';

// The report pages load on first use, so the shell's first load stays small (spec reports-and-navigation-ui).
const reportPage = (name: 'ReportsPage' | 'StatementReportPage' | 'GlDetailReportPage' | 'AgedReportPage' | 'VatReconciliationReportPage') =>
  lazy(() => import('./reports/pages').then((m) => ({ default: m[name] })));
const ReportsPage = reportPage('ReportsPage');
const StatementReportPage = reportPage('StatementReportPage');
const GlDetailReportPage = reportPage('GlDetailReportPage');
const AgedReportPage = reportPage('AgedReportPage');
const VatReconciliationReportPage = reportPage('VatReconciliationReportPage');
// The bank statement upload (spec bank-web BW64) loads on first use too.
const BankStatementUploadRoute = lazy(() => import('./bank/page').then((m) => ({ default: m.BankStatementUploadRoute })));

// The VAT returns pages load on first use too (spec vat-returns-web).
const vatPage = (name: 'VatReturnsPage' | 'VatPeriodPage') => lazy(() => import('./vatReturns/pages').then((m) => ({ default: m[name] })));
const VatReturnsPage = vatPage('VatReturnsPage');
const VatPeriodPage = vatPage('VatPeriodPage');
// The annual report page loads on first use too (spec annual-report section 7).
const AnnualReportPage = lazy(() => import('./annualReport/pages').then((m) => ({ default: m.AnnualReportPage })));
// Setup → System and modules loads on first use too (spec system-modules §5).
const SystemModulesPage = lazy(() => import('./system/SystemModulesPage').then((m) => ({ default: m.SystemModulesPage })));
// Setup → E-invoicing too (spec e-invoice-channel-seams ES94, #84).
const EInvoicingPage = lazy(() => import('./company/EInvoicingPage').then((m) => ({ default: m.EInvoicingPage })));
// Setup → Company logo loads on first use too (spec invoice-logo-and-address B, #503).
const CompanyLogoPage = lazy(() => import('./company/CompanyLogoPage').then((m) => ({ default: m.CompanyLogoPage })));
// Manufacturing shop floor terminal and planning board (spec shop-floor-planning-board #154).
const manufacturingPage = (name: 'ShopFloorPage' | 'PlanningBoardPage') =>
  lazy(() => import('./manufacturing/pages').then((m) => ({ default: m[name] })));
const ShopFloorPage = manufacturingPage('ShopFloorPage');
const PlanningBoardPage = manufacturingPage('PlanningBoardPage');
// CRM → Follow-ups, the sales assistant's list (spec sales-assistant SA83, #582).
const FollowUpsPage = lazy(() => import('./crm/pages').then((m) => ({ default: m.FollowUpsPage })));
// The approval card (spec approval-review-card, #116).
const ApprovalPage = lazy(() => import('./approvals/pages').then((m) => ({ default: m.ApprovalPage })));

function Loading({ children }: { children: ReactNode }) {
  return <Suspense fallback={null}>{children}</Suspense>;
}

export function App({ config }: { config: AppConfig }) {
  // The mock API accepts only dev tokens; the real server only tokens from the token service.
  // Dev sign-in also requires the API on the same origin (the dev server's mock), never a remote server.
  const devAuth = config.mock && config.apiBaseUrl.startsWith('/') && !config.apiBaseUrl.startsWith('//');
  const auth = useMemo<AuthService>(() => (devAuth ? new DevAuthService() : new OidcAuthService(config.oidc)), [devAuth, config]);

  // A data router, created once: the leave guard of unposted forms needs useBlocker (#237).
  const [router] = useState(() => createBrowserRouter(createRoutesFromElements(routes(config.apiBaseUrl))));

  return (
    <I18nProvider>
      <AuthProvider service={auth}>
        <RouterProvider router={router} />
      </AuthProvider>
    </I18nProvider>
  );
}

function routes(apiBaseUrl: string) {
  return (
    <>
      <Route path="/signin" element={<SignInPage />} errorElement={<RouteError />} />
      <Route path="/signin-callback" element={<AuthCallback />} errorElement={<RouteError />} />
      <Route path="/signout" element={<SignOutPage />} errorElement={<RouteError />} />
      <Route
        element={
          <RequireAuth>
            <SessionProvider apiBaseUrl={apiBaseUrl}>
              <AppFrame />
            </SessionProvider>
          </RequireAuth>
        }
      >
        <Route index element={<HomePage />} />
        <Route path="commands/:name" element={<CommandPage />} />
        <Route path="views/:id" element={<ViewPage />} />
        <Route path="records/:entity/:id" element={<RecordPage />} />
        <Route path="records/:entity/:id/do/:command" element={<RecordActionPage />} />
        {/* The report pages (spec reports-and-navigation-ui sections 2-5). */}
        <Route path="reports" element={<Loading><ReportsPage /></Loading>} />
        <Route path="reports/run/:code" element={<Loading><StatementReportPage /></Loading>} />
        <Route path="reports/gl-detail" element={<Loading><GlDetailReportPage /></Loading>} />
        <Route path="reports/aged/:kind" element={<Loading><AgedReportPage /></Loading>} />
        <Route path="reports/vat-reconciliation" element={<Loading><VatReconciliationReportPage /></Loading>} />
        <Route path="bank/statements/upload" element={<Loading><BankStatementUploadRoute /></Loading>} />
        {/* The VAT returns pages (spec vat-returns-web section 6). */}
        <Route path="annual-report" element={<Loading><AnnualReportPage /></Loading>} />
        <Route path="vat-returns" element={<Loading><VatReturnsPage /></Loading>} />
        <Route path="vat-returns/:returnCode/:periodStart" element={<Loading><VatPeriodPage /></Loading>} />
        {/* Setup → System and modules (spec system-modules section 5). */}
        <Route path="setup/system" element={<Loading><SystemModulesPage /></Loading>} />
        {/* Setup → E-invoicing (spec e-invoice-channel-seams ES94, #84). */}
        <Route path="setup/e-invoicing" element={<Loading><EInvoicingPage /></Loading>} />
        {/* Setup → Company logo (spec invoice-logo-and-address B, #503). */}
        <Route path="setup/company-logo" element={<Loading><CompanyLogoPage /></Loading>} />
        {/* Manufacturing → Shop floor terminal and Planning board (spec shop-floor-planning-board #154). */}
        <Route path="manufacturing/shop-floor" element={<Loading><ShopFloorPage /></Loading>} />
        <Route path="manufacturing/planning-board" element={<Loading><PlanningBoardPage /></Loading>} />
        {/* CRM → Follow-ups (spec sales-assistant SA83). */}
        <Route path="crm/follow-ups" element={<Loading><FollowUpsPage /></Loading>} />
        {/* A request that waits for a person (spec approval-review-card, #116). */}
        <Route path="approvals/:approvalId" element={<Loading><ApprovalPage /></Loading>} />
        <Route path="catalog" element={<WidgetCatalogPage />} />
        <Route path="*" element={<NotFoundPage />} />
      </Route>
    </>
  );
}
