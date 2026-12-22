import type { CommandResult, LocalizedText, RecordMeta, TypedError } from '../contracts/types';
import { recordForStreams } from '../records/recordModel';

/**
 * Where the app goes after a committed command (spec ui-polish U50-U52): the record the command made or changed, with a
 * short notice. The first event whose stream belongs to a record type decides (as the "Open …" link did).
 */
export interface CommitLanding {
  entity: string;
  /** The record id as its route takes it (a company prefix of the stream key dropped). */
  id: string;
  /** `/records/{entity}/{id}`, each part URI-encoded. */
  path: string;
  /**
   * `Posted {number}` / `Kinnitatud {number}` when the commit posted journal lines and drew a number; `Saved {number}` /
   * `Salvestatud {number}` when it drew a number but posted nothing (a quote); else `Saved` / `Salvestatud`.
   */
  notice: LocalizedText;
  /**
   * The commit's warnings, shown under the notice (spec command-warnings decision 10); absent when none. The form adds
   * them with `fieldLabels`, the labels of the fields they name by path (decision 14), as the record page cannot know them.
   */
  warnings?: TypedError[];
  fieldLabels?: Record<string, LocalizedText>;
}

/**
 * The landing of a command result, or null: not committed, or no event names a record type (the result page stays).
 * Preview numbers never count. `companyId` is the company the command ran in (its prefix of stream keys); `origin` is the
 * record a record action was started from.
 */
export function landingAfterCommit(
  result: CommandResult,
  records: readonly RecordMeta[],
  companyId?: string,
  origin?: { entity: string; id: string },
): CommitLanding | null {
  if (result.status !== 'committed') return null;
  const targets = result.events.map((event) => (event.stream ? recordForStreams([event.stream], records, companyId) : null)).filter((x) => x !== null);
  // A commit that drew no number made no new document: a record action then returns to its own record when the commit
  // changed it (production-web PW135: reversing MP-1 changes MO-1 first, then MP-1, and lands on MP-1). Otherwise the
  // first record the events name decides (U50: a credit memo started on its invoice lands on the credit memo).
  const drew = result.numbers.some((n) => !n.preview);
  const target = (origin && !drew && targets.find((x) => x.entity === origin.entity && x.id === origin.id)) || targets[0];
  if (!target) return null;
  const number = result.numbers.find((n) => !n.preview)?.number;
  if (!number) return savedLanding(target.entity, target.id);
  const notice: LocalizedText =
    result.journalLines.length > 0 ? { en: `Posted ${number}`, et: `Kinnitatud ${number}` } : { en: `Saved ${number}`, et: `Salvestatud ${number}` };
  return { ...savedLanding(target.entity, target.id), notice };
}

/**
 * The landing on a record with `Saved` / `Salvestatud`: a commit that drew no number, and a draft saved unchanged, which
 * lands on the draft it was opened from although its commit has no events (spec sales-invoice-drafts, Web, DR74a).
 */
export function savedLanding(entity: string, id: string): CommitLanding {
  return {
    entity,
    id,
    path: `/records/${encodeURIComponent(entity)}/${encodeURIComponent(id)}`,
    notice: { en: 'Saved', et: 'Salvestatud' },
  };
}
