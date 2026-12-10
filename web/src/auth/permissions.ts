import type { CommandMeta } from '../contracts/types';

/**
 * Whether the user may run a command (docs/specs/explain-palette-et.md decision 10, docs/specs/slice-4/internal-commands.md
 * IC7): it is in the catalogue and the user's scopes cover every scope the metadata lists for it. A command without
 * listed scopes may be run (the server still decides); the generated metadata lists a scope for every command, since
 * the commands only platform workers run are internal and left out of it. An unknown command (undefined) may not.
 */
export function canRun(command: CommandMeta | undefined, userScopes: readonly string[]): boolean {
  if (!command) return false;
  const scopes = command.scopes ?? [];
  return scopes.every((scope) => userScopes.includes(scope));
}

/**
 * The session's `permitted` (spec ui-permissions U66): with the server's list (`GET /me/commands` for the company),
 * a command may be run when it is in the catalogue and in the list; without it (null: an older server, or the read
 * failed), {@link canRun} decides.
 */
export function permittedBy(
  commands: readonly CommandMeta[],
  userScopes: readonly string[],
  myCommands: readonly string[] | null,
): (name: string) => boolean {
  const byName = new Map(commands.map((c) => [c.name, c]));
  if (myCommands !== null) {
    const listed = new Set(myCommands);
    return (name) => byName.has(name) && listed.has(name);
  }
  return (name) => canRun(byName.get(name), userScopes);
}

/**
 * The session's `operationPermitted` (spec file-upload decision 12): a route operation authorized like a command but
 * not one (`attachment.upload`) is in no catalogue, so the server's list (`GET /me/commands`) alone decides. Without
 * the list (null: an older server, or the read failed) no operation is offered.
 */
export function operationPermittedBy(myCommands: readonly string[] | null): (name: string) => boolean {
  if (myCommands === null) return () => false;
  const listed = new Set(myCommands);
  return (name) => listed.has(name);
}
