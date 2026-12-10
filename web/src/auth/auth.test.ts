import { User } from 'oidc-client-ts';
import { DevAuthService, toAuthUser } from './auth';

// The top bar must show the signed-in person, never their token subject. The subject (`sub`) is an
// opaque id: it identifies the principal (GET /principals/{id}) and must not leak into `email`, where
// the user menu would print it as if it were an address.

function oidcUser(profile: Record<string, unknown>): User {
  return new User({
    access_token: 'tok',
    token_type: 'Bearer',
    profile: { iss: 'https://id.example', aud: 'newday-web', exp: 4102444800, iat: 1700000000, ...profile } as User['profile'],
  });
}

describe('toAuthUser', () => {
  it('id is the token subject; name and email come from their claims', () => {
    const user = toAuthUser(oidcUser({ sub: '7b0c1d2e-0000-4000-8000-000000000001', name: 'Dev Accountant', email: 'accountant@dev' }));
    expect(user.id, 'the principal id is the token subject').toBe('7b0c1d2e-0000-4000-8000-000000000001');
    expect(user.name).toBe('Dev Accountant');
    expect(user.email).toBe('accountant@dev');
    expect(user.accessToken).toBe('tok');
  });

  it('a token without an email claim has an empty email, never the subject', () => {
    // [SCENARIO] Before this change the subject was put into `email` and the top bar showed a GUID.
    const user = toAuthUser(oidcUser({ sub: '7b0c1d2e-0000-4000-8000-000000000002', name: 'Dev Admin' }));
    expect(user.email, 'a missing email must be empty, not the subject').toBe('');
    expect(user.id).toBe('7b0c1d2e-0000-4000-8000-000000000002');
  });
});

describe('DevAuthService', () => {
  afterEach(() => window.sessionStorage.clear());

  it('uses the email as the id', async () => {
    // [SCENARIO] Dev users have no subject of their own; the mock identifies them by email.
    const service = new DevAuthService();
    await service.signIn({ username: 'accountant@dev' });
    const user = await service.getUser();
    expect(user?.id, 'a dev user\'s id is their email').toBe('accountant@dev');
    expect(user?.email).toBe('accountant@dev');
    expect(user?.name).toBe('Accountant (dev)');
  });
});
