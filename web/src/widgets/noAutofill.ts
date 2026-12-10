/**
 * The attributes that keep the browser's and password managers' autofill out of a business field (#217, spec
 * docs/specs/ui-permissions.md U73-U77): `autocomplete="off"`, and the ignore hints of LastPass (`data-lpignore`),
 * 1Password (`data-1p-ignore`), Bitwarden (`data-bwignore`) and Dashlane (`data-form-type="other"`). Every input the
 * shared widgets render spreads this; it is written here only, never per screen. The sign-in pages of the token
 * service do not use it: password managers must keep working there.
 */
export const NO_AUTOFILL = {
  autoComplete: 'off',
  'data-lpignore': 'true',
  'data-1p-ignore': 'true',
  'data-bwignore': 'true',
  'data-form-type': 'other',
} as const;
