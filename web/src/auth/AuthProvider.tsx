import { IconLogin } from '@tabler/icons-react';
import { createContext, useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react';
import { Navigate, useLocation, useNavigate } from 'react-router';
import { useI18n } from '../i18n';
import { isLocalPath, type AuthService, type AuthUser } from './auth';
import { DEV_USERS } from './devUsers';

interface AuthState {
  service: AuthService;
  user: AuthUser | null;
  loading: boolean;
  refresh: () => Promise<AuthUser | null>;
  signOut: () => Promise<void>;
  /** The API no longer accepts the token: forget it here only and show Sign in (it returns to the page). */
  signInAgain: () => Promise<void>;
}

const AuthContext = createContext<AuthState | null>(null);

export function AuthProvider({ service, children }: { service: AuthService; children: ReactNode }) {
  const [user, setUser] = useState<AuthUser | null>(null);
  const [loading, setLoading] = useState(true);

  const refresh = useCallback(async () => {
    const current = await service.getUser().catch(() => null);
    setUser(current);
    setLoading(false);
    return current;
  }, [service]);

  useEffect(() => {
    void refresh();
  }, [refresh]);

  // Signed out here whatever the service answers (F2): a failed server sign-out must not leave the app looking signed in.
  const signOut = useCallback(async () => {
    try {
      await service.signOut();
    } catch {
      // The service could not end its own session; this one ends anyway.
    } finally {
      setUser(null);
    }
  }, [service]);

  const signInAgain = useCallback(async () => {
    await service.forget?.().catch(() => undefined);
    setUser(null);
  }, [service]);

  return <AuthContext.Provider value={{ service, user, loading, refresh, signOut, signInAgain }}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthState {
  const value = useContext(AuthContext);
  if (!value) throw new Error('useAuth must be used inside AuthProvider');
  return value;
}

/** Renders children only when signed in; otherwise goes to the sign-in page. */
export function RequireAuth({ children }: { children: ReactNode }) {
  const { user, loading } = useAuth();
  const { t } = useI18n();
  const location = useLocation();
  if (loading) return <p className="app-status">{t('app.loading')}</p>;
  if (!user) return <Navigate to="/signin" replace state={{ returnTo: location.pathname + location.search }} />;
  return <>{children}</>;
}

/** The sign-in screen: a button for OIDC, or the seeded users in development. */
export function SignInPage() {
  const { service, user, refresh } = useAuth();
  const { t, locale, setLocale } = useI18n();
  const navigate = useNavigate();
  const location = useLocation();
  const requested = (location.state as { returnTo?: string } | null)?.returnTo;
  const returnTo = isLocalPath(requested) ? requested : '/';
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);

  if (user) return <Navigate to={returnTo} replace />;

  const signIn = async (username?: string) => {
    setBusy(true);
    setFailed(false);
    try {
      await service.signIn({ username, returnTo });
      if (service.kind === 'dev') {
        await refresh();
        navigate(returnTo, { replace: true });
      }
    } catch {
      setFailed(true);
      setBusy(false);
    }
  };

  return (
    <main className="signin">
      <div className="signin-panel">
        <div className="signin-head">
          <h1 className="signin-title">{service.kind === 'dev' ? t('auth.devTitle') : t('auth.signInTitle')}</h1>
          <div className="segmented" role="group" aria-label={t('shell.language')}>
            {(['et', 'en'] as const).map((l) => (
              <button key={l} type="button" className="segmented-item" aria-pressed={locale === l} onClick={() => setLocale(l)}>
                {l.toUpperCase()}
              </button>
            ))}
          </div>
        </div>
        <p className="muted">{service.kind === 'dev' ? t('auth.devHelp') : t('auth.signInHelp')}</p>
        {failed && (
          <p className="notice notice-danger" role="alert">
            {t('auth.failed')}
          </p>
        )}
        {service.kind === 'dev' ? (
          <ul className="signin-users">
            {DEV_USERS.map((u, index) => (
              <li key={u.email}>
                <button type="button" className={index === 0 ? 'button button-primary signin-user' : 'button signin-user'} disabled={busy} onClick={() => void signIn(u.email)} autoFocus={index === 0}>
                  <IconLogin size={16} stroke={1.75} aria-hidden="true" />
                  <span>{u.email}</span>
                  <span className="muted">{u.name}</span>
                </button>
              </li>
            ))}
          </ul>
        ) : (
          <button type="button" className="button button-primary" disabled={busy} onClick={() => void signIn()} autoFocus>
            <IconLogin size={16} stroke={1.75} aria-hidden="true" />
            {busy ? t('auth.signingIn') : t('auth.signIn')}
          </button>
        )}
      </div>
    </main>
  );
}

/**
 * /signout: the user menu and the palette come here first, so a dirty form asks before it is thrown away
 * (#237, review M4) and is gone (no beforeunload prompt) before the browser goes to the token service.
 */
export function SignOutPage() {
  const { signOut } = useAuth();
  const { t } = useI18n();
  const navigate = useNavigate();
  const started = useRef(false);

  useEffect(() => {
    if (started.current) return; // React StrictMode runs effects twice
    started.current = true;
    void signOut().then(() => navigate('/signin', { replace: true }));
  }, [signOut, navigate]);

  return (
    <main className="signin">
      <div className="signin-panel">
        <p className="muted">{t('auth.signingOut')}</p>
      </div>
    </main>
  );
}

/** Shown when a page outside the app frame fails to render or its route fails. */
export function RouteError() {
  const { t } = useI18n();
  return (
    <main className="signin">
      <div className="signin-panel">
        <p className="notice notice-danger" role="alert">
          {t('app.renderFailed')}
        </p>
        <a href="/">{t('app.retry')}</a>
      </div>
    </main>
  );
}

/** The OAuth error code on a rejected sign-in (oidc-client-ts ErrorResponse carries it as `error`). */
function oauthErrorCode(reason: unknown): string | undefined {
  if (typeof reason !== 'object' || reason === null || !('error' in reason)) return undefined;
  const code = (reason as { error: unknown }).error;
  return typeof code === 'string' ? code : undefined;
}

/**
 * Completes the OIDC redirect at /signin-callback. The token service answers access_denied when the person
 * signed in but has no access to this tenant (not invited, or revoked); the screen says so (spec I60).
 */
export function AuthCallback() {
  const { service, refresh } = useAuth();
  const { t } = useI18n();
  const navigate = useNavigate();
  const [failure, setFailure] = useState<'failed' | 'noAccess' | null>(null);
  const started = useRef(false);

  useEffect(() => {
    if (started.current) return; // React StrictMode runs effects twice; the code can be redeemed once
    started.current = true;
    service
      .completeSignIn(window.location.href)
      .then(async (returnTo) => {
        await refresh();
        navigate(returnTo, { replace: true });
      })
      .catch((reason: unknown) => setFailure(oauthErrorCode(reason) === 'access_denied' ? 'noAccess' : 'failed'));
  }, [service, refresh, navigate]);

  return (
    <main className="signin">
      <div className="signin-panel">
        {failure ? (
          <>
            <p className="notice notice-danger" role="alert">
              {failure === 'noAccess' ? t('auth.noAccess') : t('auth.failed')}
            </p>
            <a href="/signin">{t('auth.signIn')}</a>
          </>
        ) : (
          <p className="muted">{t('auth.signingIn')}</p>
        )}
      </div>
    </main>
  );
}
