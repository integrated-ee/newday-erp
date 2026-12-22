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
  // An answer from what the server keeps (a retry of what an earlier send, or an approval, committed): it says that
  // nothing new was done (review 2 of #871).
  if (result.duplicate === true) return { ...savedLanding(target.entity, target.id), notice: duplicateNotice(number, result.journalLines.length > 0) };
  if (!number) return savedLanding(target.entity, target.id);
  const notice: LocalizedText =
    result.journalLines.length > 0 ? { en: `Posted ${number}`, et: `Kinnitatud ${number}` } : { en: `Saved ${number}`, et: `Salvestatud ${number}` };
  return { ...savedLanding(target.entity, target.id), notice };
}

/** The notice of a commit the server answered from what it keeps: done before, nothing new now. */
function duplicateNotice(number: string | undefined, posted: boolean): LocalizedText {
  if (number && posted) return { en: `Already posted as ${number}; nothing new was posted`, et: `Juba kinnitatud numbriga ${number}; uut ei kinnitatud` };
  if (number) return { en: `Already saved as ${number}; nothing new was saved`, et: `Juba salvestatud numbriga ${number}; uut ei salvestatud` };
  return { en: 'Already saved; nothing new was saved', et: 'Juba salvestatud; uut ei salvestatud' };
}

/** The landing with a sentence added to its notice. */
function withSentence(landing: CommitLanding, sentence: LocalizedText): CommitLanding {
  return { ...landing, notice: { en: `${landing.notice.en}. ${sentence.en}`, et: `${landing.notice.et}. ${sentence.et}` } };
}

/**
 * The landing of a commit sent after an earlier send of the same form got no answer and was not found committed (reviews
 * 2 and 4 of #871): its notice adds that the earlier one may still wait for a person's approval, or may have been saved
 * (a lookup the server answered 400, before the kernel, tells nothing).
 */
export function withEarlierMayWait(landing: CommitLanding): CommitLanding {
  return withSentence(landing, {
    en: 'What you sent before, whose answer was lost, may have been saved, or may still wait for approval: see the queue',
    et: 'Varem saadetu, mille vastus kadus, võib olla salvestatud või veel kinnitamist oodata: vaata töölauda',
  });
}

/**
 * The landing of a posting committed while a *Save draft* of the same form waits for a person's approval (review 3 of
 * #871): its notice says that the save still waits, so a draft approved later does not come as a surprise.
 */
export function withDraftSaveWaits(landing: CommitLanding): CommitLanding {
  return withSentence(landing, {
    en: 'The draft save you sent before still waits for approval: see the queue',
    et: 'Varem saadetud mustandi salvestamine ootab veel kinnitamist: vaata töölauda',
  });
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
