import type { TypedError } from '../contracts/types';

export interface FieldErrorMap {
  /** Errors per normalized field path, e.g. `name` or `lines[1].quantity`. */
  byPath: Record<string, TypedError[]>;
  /** Errors with no field, or whose field is not on the form. Shown in the form's error summary. */
  unplaced: TypedError[];
}

export { mapErrorsToFields, normalizeFieldPath } from './errorMapping';
