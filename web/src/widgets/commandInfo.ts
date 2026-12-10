import { createContext } from 'react';

/** What the app knows about commands, for widgets that offer one (suggested next steps). */
export interface CommandInfo {
  /** The localized label of a contract name. */
  label: (command: string) => string;
  /** False for commands this user cannot open here, so no dead-end button is offered. */
  isAvailable: (command: string) => boolean;
}

export const CommandInfoContext = createContext<CommandInfo | null>(null);
