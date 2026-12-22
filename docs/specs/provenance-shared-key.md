# A reason that names many people: seal it once, share its key (#811)

## For Villem

**The problem.** Every command keeps the reason you or an agent gave. A reason may name a person, so it is stored
encrypted, and it becomes unreadable when any of the people it concerns is erased. Today it is encrypted for one person,
the result again for the next person, and so on. Each round makes the text a third longer. Ten people are fine (4 kB),
forty take 22 MB, fifty 400 MB, and the command fails. "People" here means every customer and vendor, companies included.
A currency revaluation or a large payment file can reach that.

**What changes (your decision of 22 Dec 2026, "shared key").** The text is encrypted once, with a new random key made for
that text alone. That key is split into one share per person, and each share is encrypted with that person's own key.
Reading the text needs every share.

**What you get**

- A command naming 1,000 customers keeps its reason in about 65 kB. The size grows by 65 characters per person.
- Erasing any one person makes the text unreadable for everyone, exactly as now.
- Reasons already stored stay readable, and stay erasable. Nothing is rewritten.
- One plan may touch at most 5,000 records (a limit that exists today). That is also the limit here, and a simulation
  gives the same clear refusal as the real run.

**What is stronger than now**

- The same reason written twice for the same people no longer looks the same in the database.
- The text is tied to the exact list of people it was encrypted for, not only to one person at a time.

**What is weaker than now**

- Encryption of these texts now needs good random numbers each time. Until now only making a person's key did. If the
  random source were broken, a text could be read without anybody's key. We use the same source as for the keys.
- The same text no longer gives the same stored bytes, so nobody can check a stored text by encrypting it again.
- The splitting and joining of the key are a few lines of our own. The encryption itself stays the library we use now.
- The number of people is visible at a glance in the encrypted text. It says nothing new: the ids of those people are
  already stored openly next to it.

**Please decide** (the spec is written with the recommended answer; approving it accepts them)

| Question | Recommended |
| --- | --- |
| After the first deploy the server cannot be put back to an older version, because the older one cannot read the new form. Is that acceptable? | Yes. An older server then refuses to start, instead of showing encrypted text as a reason. A problem is then fixed with a newer version; restoring a backup from before the deploy would lose what was entered since |
| A person asks for a copy of their data. A pending or decided approval names them and others in one reason. Does the copy include that reason? | Yes, the whole text, as it does today when it names one person. You read the copy before handing it over, because the text may name others |

---

**Status.** Draft, 22 Dec 2026, for `villem-approved`. **Issue.** #811. Amends section 6 and section 7 (*Approvals*) of
[provenance-and-activity-log](provenance-and-activity-log.md), decision 3 of
[personal-data](slice-4/personal-data.md), [ADR 0024](../adr/0024-personal-data-crypto-shredding.md) item 4 and
[ADR 0028](../adr/0028-provenance-envelope-and-activity-log.md) items 6 and 10 (*Errata*).

Notation as in [slice-1](slice-1.md). **Person** means a personal-data subject (`{kind}:{id}`), companies included.
**Text** means a provenance reason or one source label. **Old form** is `pd1:`, nested when there are several people;
**new form** is `pd2:`. P, Q, N and the toy module `pd-test` are those of the personal-data spec.

## What stays as it is

Whom a text is sealed for and with which of their keys (`ProvenanceSealing.SealsOf`), the order of the people (kind, then
id, ordinal), a text of a step that seals nothing of anyone (stored as written), what a reader sees (`[erased]` as soon as
one person is erased or restricted), every other personal member (one person each, `pd1:`), and the activity log.

## Decisions

1. **One person: the old form. Two or more: the new form.** With one person there is nothing to share: `pd1:` has no
   nesting, is smaller, is already pinned by vectors, and is what most rows hold. The kernel never writes a nested `pd1:`
   again. Every text is sealed on its own: a reason and three labels have four keys.

2. **The stored form.** `pd2:{kinds}:{body}:{shares}`
   - `{kinds}`: one letter per person in sealing order, `m` (master key) or `d` (document key); at least two.
   - `{body}`: unpadded base64url of the text sealed with the text's key: AES-256-GCM-SIV, all-zero nonce, the UTF-8 text
     padded to 16-byte buckets as in `pd1:`, then the 16-byte tag.
   - `{shares}`: per person, in the same order, exactly 64 base64url characters: the 32-byte share sealed with that
     person's key of that kind, same cipher and nonce, not padded (its length is fixed), then the 16-byte tag.
   - Length for `n` people and `b` UTF-8 bytes of text: `6 + 65n + ceil(4/3 · (16 · (floor(b/16) + 1) + 16))`
     characters. That is **177 + 65n for 100 ASCII characters**, and 4,038 + 65n for 3,000 bytes, the longest reason a
     caller can send.

3. **Old, new and plain text are told apart by the prefix, never by guessing.** `pd1:` and `pd2:` are separate parsers,
   and each refuses the other's form. Sealing and opening are separate operations: today `ProvenanceSealing.Chain` picks
   the direction from what the text looks like.
   - Old: layers are opened while the text has the `pd1:` form, at most one per person, as today.
   - New: opened once. What comes out is plain text and is never opened again.
   - A result that still has either sealed form reads as `[erased]`; ciphertext is never shown (PV104).
   - **A typed reason that has a sealed form is refused** by the shared rule `ReasonRules.TextProblem`
     (`provenance.invalid-reason`, rule `plain-text`), so on REST, MCP, uploads, reason members and schedules. Today such
     a reason is stored, and the layer loop then opens it: whoever holds an old database dump and may run a command
     naming the same person could have the server decrypt a copied reason. A file label with that form is not refused; it
     reads as `[erased]`.

4. **The key and its shares: XOR, all of n.** For each text the kernel draws `n` independent random 32-byte shares; the
   text's key is their XOR. This is the same as drawing a random key and splitting it: the key is uniformly random, and
   any `n - 1` shares say nothing about it.
   - **Random source:** `System.Security.Cryptography.RandomNumberGenerator`, part of .NET and already the source of
     every person's key. If it fails it throws, and nothing commits. It is not an option anybody can configure.
   - **No new dependency and no cipher of our own.** The cipher is the `GcmSivBlockCipher` of BouncyCastle that ADR 0024
     approved. XOR splitting is not a cipher; it is the only new cryptographic code and is pinned by vectors.
   - The key and shares live in memory only while the text is sealed or opened, and their buffers are cleared after.

5. **What each part is bound to (associated data, UTF-8).** `{path}` is the member path as today (`provenance.reason`,
   `provenance.sources[i].label`), `{person}` is `{kind}:{id}`.
   - Body: `pd2/{path}`, then for each person in order a line feed and `{person}/{m|d}`.
   - Share `i` of `n` (from 1): `{person}/{path}/pd2-share/{i}/{n}`.
   - So a text does not open under another member, for another person, or with a changed list, order or key kind. A
     member path never holds `/`, so a share can never pass as a `pd1:` text of the same person, or the reverse.
   - Not bound: the command. Somebody who can write to the database could already move a reason between two commands with
     the same people. That stays (*Known limits*).

6. **Reading.** An approval lists its people (`provenanceSealedFor`), so each share is opened with its own person. An
   audit record's people are those its read set names, some of whom the text was not sealed for (as today). Shares and
   candidates have the same order, so each share is tried from the candidate after the last match: at most about two
   attempts per candidate, never `n × m`. The first share nobody opens gives `[erased]`. The people found then form the
   list the body is checked with.
   - **A key that is lost, not erased:** in an approval it is a fault (`PersonalDataKeyMissingException`), in an audit
     record it reads `[erased]`. Both as today (ADR 0028 item 6).

7. **Randomness is taken in the kernel's commit, never in a decision.** Handlers, validators, reactors, policy and
   simulation get no random value, as design rule 2 asks. Shares are drawn while the commit serialises its rows, where
   the clock is read and new people's keys are drawn today. It follows:
   - **Retries of a command** compare fingerprints, and a caller's provenance is in none of them (PV25). The exception is
     the kernel's own `approval.request`, whose command carries the provenance. Its fingerprint is computed with the
     texts masked (`*`), so it holds no randomness and no hash of a person's text. Nothing compares stored ones: a
     retry of a waiting plan is found through the approval (PD79).
   - **A conflicting attempt** is decided again and draws new shares; only the committed ones are stored.
   - **Copies differ.** The five copies of a waiting approval's reason (`command_log`, the audit record's command and
     provenance, the event, the state) are sealed one by one and have different bytes and the same text.
   - **Replay and rebuild** give the same *values*, not the same *bytes*. Events and audit records are never rewritten. A
     rebuilt approval state is opened from its event and sealed again. ADR 0024's "replays and rebuilds write identical
     bytes" stays true for `pd1:` only. "Rebuild = state" is compared on opened values, as the tests do today.

8. **Erasure and restriction.** The rule for a text is the rule for its people: it opens only when everyone's share
   opens **and** nobody is erased or restricted.
   - Shredding a person's key makes their share, and so the text's key, gone for good, in every copy and backup, with
     the bound ADR 0024 gives (the key store's backup retention).
   - A person erased during retention keeps the document key, so a `d` share would open. The master key is gone, so the
     read is `[erased]`, as today (PV82).
   - A commit that finds a person's key erased, or erases it itself, stores `[erased]` instead of the text, as today.

9. **Approvals.** `IProvenanceCarrier` stays as it is. The inventory walk hands a text of several people to sealing and
   opening **once, with the whole list**, instead of once per person. For looking up subjects and keys it still lists one
   `PersonalText` per person, for the stored forms too. When the approval runs, each command's audit record is sealed for
   that command's own people.

10. **Export (fixes a fault found while writing this).** On PostgreSQL the export of a person whose approval names two or
    more people is wrong today: it gives the inner layer's ciphertext for the outermost person and throws
    `PersonalDataKeyMissingException` for any other. The in-memory kernel lists the text. The rule, for old and new forms
    and both kernels: the text is listed for each exported person it is sealed for, when everyone's share opens. A
    restricted person's share opens only with `includeRestricted` **and** when that person is exported too. The item is
    marked `restricted` when any of its people is.

11. **In-memory kernel.** It keeps texts plain and hides them, and `ProvenanceSealing.Hide` already hides a text when any
    of its people is hidden: unchanged. The same goes for `PersonalDataViews.Mask`. It draws no shares, so nothing about
    size can be proven on it.

12. **The upper bound is the plan footprint; no new limit.** Every person a text is sealed for is a stream the plan
    reads (`person-data.subject/{kind}:{id}`), and the kernel refuses a plan that touches more than 5,000 distinct names
    with `kernel.plan-too-large` (rule `plan-footprint`), in simulate and execute, on both kernels, before anything is
    sealed ([period-close](slice-4/period-close.md) decision 17). So `n` is at most 5,000 and in practice lower, since a
    revaluation also counts each open item. At 5,000 people a 100-character reason takes 325 kB. A second limit would
    refuse commands that work.

13. **Keys are fetched together.** Two places ask the key store person by person today, against ADR 0024 ("one
    key-store round trip") and PD63: a commit that seals a reason for people it names only as a journal party, and
    `FindAuditAsync` (so the activity log and explain). At 1,000 people that is 1,000 to 2,000 round trips.
    - The commit adds `SealsOf` of each step **that has a text** to the keys it creates in one call. A step without a
      reason or label still creates no key for it.
    - `FindAuditAsync` reads its rows, then fetches the keys of their commands and sealed texts in one call.

14. **Deployment: one release, with a mark in the schema.** Kernel schema 21 changes no table. It exists so that an older
    server refuses to start on a database that may hold `pd2:` (`KernelSchema.EnsureKnown`).
    - **During the deploy** the old server answers until the new one is ready (`infra/live/release.sh`; one replica).
      What it does with a `pd2:` text: it shows the ciphertext, never the text. If it *decides an approval* whose reason
      is in the new form, it seals that ciphertext again, and the reason of that state and of the commands it ran reads
      `[erased]` from then on; `approval.requested` keeps the original. This needs an approval stored by the new server
      and decided on the old one within seconds. Accepted.
    - **Rejected: two releases** (first read, then write). It closes that gap at the cost of a second release, for one
      company on one replica. Worth it when several replicas run.
    - A backup from before the deploy opens with the new server: it reads both forms.

15. **What the stored form shows.** The number of people, each one's key kind, the text's length to 16 bytes, and
    nothing about who they are. The row already holds their ids in plain text (`audit_record.reads`,
    `personal_data_reference`, `provenanceSealedFor`), and the nesting showed the number too.

### Rejected

| Alternative | Why not |
| --- | --- |
| Give each person a copy of the whole key | Erasing one person would leave the text readable with the others' keys |
| Nest as today, but without base64 between the layers | Deterministic, and only about 21 characters per person. But every layer encrypts all the layers before it: about 200 MB of work per copy at 5,000 people, and every read pays it. Villem chose the shared key |
| Derive the text's key from everybody's keys, storing no shares | Smallest and deterministic, but a key derivation of our own design from long-lived keys |
| Shamir's secret sharing | Made for "k of n". We need all of n, and XOR is that without a library |
| Only a limit on people | Refuses a revaluation a company must post |

## Public surface

- `PersonalDataSharedCipher` (`NewDay.Kernel`, static), beside `PersonalDataCipher`, which does not change:
  - `const string Prefix = "pd2:"`
  - `string Seal(string memberPath, string plaintext, IReadOnlyList<SharedKeyHolder> people)`. Fewer than two people, or
    one twice, is an `ArgumentException`.
  - an internal overload that also takes the shares, for the vectors; production code never calls it with its own
  - `IReadOnlyList<PersonalDataKeyKind>? SealedWith(string? value)`: each person's key kind, or null when not this form
  - `bool TryOpen(string memberPath, string sealedText, IReadOnlyList<SharedKeyHolder> people, out string? plaintext)`:
    never throws on a damaged text
- `sealed record SharedKeyHolder(PersonalDataSubject Subject, PersonalDataKeyKind Kind, ReadOnlyMemory<byte> Key)`
- No command, event, query, wire contract or web change.

## Scenarios

Keys below are 32 consecutive byte values: K00 = `00..1f`, K20 = `20..3f`, K60 = `60..7f`. C = `customer:…c0c1`,
V = `vendor:…c0c2`, R = `resource:…c0c3` (ids `00000000-0000-4000-8000-00000000c0c1` and so on). Shares: S1 = `40..5f`,
S2 = 32 × `a5`, S3 = `c0..df`. The expected values come from OpenSSL's AES-GCM-SIV (Python `cryptography`), with a script
that also gives the pinned `pd1:` values of PD6.

Toy command `pd-test.post-group(billed[], noted[])` (new): posts one entry with two opposite lines per *billed* person as
their party (so nobody is left with a balance) and saves a personal note (master data) for each *noted* person.

### The form (unit tests)

| Id | Given / When | Then |
| --- | --- | --- |
| PSK1 | Seal with fixed shares: (a) `provenance.reason`, "Mari Maasikas asked for a refund", C `d` K00 and V `m` K20, S1 S2; (b) the empty text, the same; (c) `provenance.sources[0].label`, "Õie Õunapuu.pdf", C `d` K00, R `d` K60, V `m` K20, S1 S2 S3 | Exactly the values under *Vectors*; each opens to its text |
| PSK2 | (a) of PSK1, opened with: another member path; another person in either place; the people swapped; another key kind; a wrong key for either person; only one person; a third person added | Not opened, no exception |
| PSK3 | (a) with one character of the body or of either share changed; the shares swapped; one share removed or doubled; the shares of another text of the same people | Not opened, no exception |
| PSK4 | `pd2:`; `pd2:d:…` (one person); `pd2:dx:…`; a missing part; a body that is not whole blocks; shares not `64n` characters; `pd1:dm:…`; every `pd1:` value of PD6; plain text | None has the new form, and `PersonalDataCipher.SealedWith` is null for every `pd2:` value |
| PSK5 | The same text sealed twice for the same people through the public method | Body and every share differ; both open |
| PSK6 | A list with one person, no people, or the same person twice | `ArgumentException` |

### Sealing, reading, erasing (both kernels; storage checks on PostgreSQL)

| Id | Given | When | Then |
| --- | --- | --- | --- |
| PSK7 | P, Q, N registered | `post-group` billed [P], noted [Q], with reason "Refund agreed with Mari and Jaan" and two labelled sources; one with billed [P] only; `pd-test.note-segment`, which names nobody | All read as written. Stored: the first `pd2:dm:…` (P before Q) for the reason and each label, each with other shares; the second `pd1:d:…`; the third as written. No table holds the first two reasons in plain text |
| PSK8 | PSK7 | Erase P after retention; on a fresh copy erase Q instead; on another erase N | `[erased]` for the first command's reason and labels after P's and after Q's erasure; after N's all read as written. `hasReason` stays true |
| PSK9 | PSK7; P erased during retention | Read; then maintenance shreds P's document key; read | `[erased]` both times (PV82 with two people) |
| PSK10 | A toy command that seals for P and N and also reads Q's subject stream | Read; erase Q | As written both times: Q's candidate is passed over |
| PSK11 | Audit rows holding old nested texts for two and three people (written as today's code writes them), beside a `pd2:` and a one-person row | Read the page; erase one of the three; read | All as written; then `[erased]` exactly where that person is one of the text's people |
| PSK12 | An audit row holding a `pd2:` text sealed again in `pd1:` (an old server's approval, decision 14) | Read | `[erased]`; never a text starting `pd1:` or `pd2:` |
| PSK13 | PSK7's reason; the key row of P deleted, not erased (PostgreSQL) | Read the audit record; read a waiting approval naming P and Q | `[erased]`; `PersonalDataKeyMissingException` |

### Approvals, retries, rebuild

| Id | Given | When | Then |
| --- | --- | --- | --- |
| PSK14 | A rule: agents' `pd-test.post-group` needs approval | Bot proposes billed [P], noted [Q] with a reason and a label; read state, event and audit; Cy approves; read the command's audit; erase Q | While waiting: the five stored copies are `pd2:`, all different, no plain text; every read as written. The command commits with the stored reason. After the erasure the state, event and both audit records read `[erased]` |
| PSK15 | PSK14 waiting | Bot sends the same plan again | The same approval, as PD79. On two fresh databases sharing one key store, `command_log.fingerprint` of `approval.request` is equal |
| PSK16 | PSK7 committed | Retry the first command with the same id and another reason | `Duplicate`; the stored reason's bytes are unchanged |
| PSK17 | A conflict between the phases of PSK7's first command (test hook) | Execute | One audit record; its reason opens |
| PSK18 | PSK14 waiting | `RebuildProjectionsAsync`; then the same after Q's erasure | `event`, `audit_record` and `command_log` bytes unchanged; the state equals the one before on opened values, then reads `[erased]` |
| PSK19 | P registered, no document key yet | Simulate PSK7's first command | As executed (steps, entries, errors); no key created, nothing written |

### Size, limit, key store (PostgreSQL unless stated)

| Id | Given | When | Then |
| --- | --- | --- | --- |
| PSK20 | 1,000 registered people | Simulate, then execute `post-group` billing all with a 100-character reason; a fresh kernel reads its audit record; one person is erased; read | Both succeed alike. The stored reason has exactly 65,177 characters. Execute sends at most 2 commands to the key database, the read at most 2. Execute and read each take under 20 seconds. The reason reads as written, then `[erased]` |
| PSK21 | 300 people, `post-group` held for approval | Propose; approve | Each of the five copies has 19,677 characters; the command commits |
| PSK22 | Both kernels, footprint limit 60; reason given | Simulate and execute `post-group` with as many people as fit; with one more | The first commits. The second is refused `kernel.plan-too-large`, the same in both modes and both kernels; no key created, nothing written |
| PSK23 | 50 commands, each naming 10 people | A fresh kernel reads the activity log, limit 50 | All reasons as written; at most 2 commands to the key database |
| PSK24 | A person without a document key | `post-group` billing them without a reason; then with one | No document key; then one, created in the commit's single call |

### Export, input, schema

| Id | Given | When | Then |
| --- | --- | --- | --- |
| PSK25 | PSK14 waiting; also an approval stored in the old nested form (both kernels; the old form on PostgreSQL) | Export [P]; [Q]; [P, Q] | The reason and label in full from the event and the command, once per exported person; no ciphertext, no exception |
| PSK26 | PSK25; P billed and Q billed; P erased during retention | Export [Q]; [Q] with restricted data; [P, Q] with restricted data | Not listed; not listed; listed for both, marked `restricted` |
| PSK27 | A valid `pd1:` and a valid `pd2:` value | As a reason on REST, MCP, an upload, a reason member and `schedule.create` | `provenance.invalid-reason`, rule `plain-text`, at each one's field; nothing written. "pd2: see the note" is accepted |
| PSK28 | A database at schema 20 with data | Start the new kernel; then, as an older kernel would see it, start on a database one version ahead of the kernel | Schema 21, no table or business row changed; refused ("newer than this kernel"), nothing read or written |

### Vectors (PSK1)

```text
(a) pd2:dm:3fm4GjgCCqZvq2EwS6Jle4L5HT1kRTmQHc4laNKDlmSWnU26OLYcokLvJ5-u3n5KxRNCPkfM3SfyvSLSBqe_1A:6KIFg7HveK-CARQE8eDi4QwmUznMb-rPtfrLOH-299VGVv_DyhwDRP5GRrWA_AsWPRZ4mo85bcfpuYctlg_r_j2fr2Nyeaj1OmzgLswXiL4LNDI6eiinjBgBTJmhHctQ
(b) pd2:dm:H63fyPF6UZa4WqFSs5HE8slS8s9MG0RdGGP3MQrurgY:6KIFg7HveK-CARQE8eDi4QwmUznMb-rPtfrLOH-299VGVv_DyhwDRP5GRrWA_AsWPRZ4mo85bcfpuYctlg_r_j2fr2Nyeaj1OmzgLswXiL4LNDI6eiinjBgBTJmhHctQ
(c) pd2:ddm:GpGiBXw5jsvga6xyMpn6Q4rTavWban2T14MghHy-wr8k175r0Rn4Cp4tqhddgH7W:ZY7yrIgJnBK7hA-Hnt8vzRcMrBA5j6vhmv042bOya_RUvXaP7pjhtJ8vpIGAFYuYTa9v_3jFV0MgUF9CZYJ_S36PRSdDY5Gz20w_l1wmkf2FjSg7-h5QTNTr21_UxvsJXBzGWjfhFOfgUk-Q_9yMAYwM2d0A48RAa98fgy1SFlLgY-pEcPueMxnKdp9Ov6NH
```

## Invariants (property-tested)

- **PSK-P1** Any text, any 2 to 40 people with random keys and kinds: opening gives the text; with any one key missing or
  replaced it does not open. The length follows decision 2.
- **PSK-P2** Any single changed character of a stored text: not opened, no exception.
- **PSK-P3** Old nested texts of 1 to 6 people open as today, with any people named besides them.
- **PSK-P4** Random people, commands, erasures and restrictions on both kernels: a reason reads `[erased]` exactly when
  one of its people is erased or restricted; both kernels read and export the same; no read returns `pd1:` or `pd2:`.
- **PSK-P5** Simulate = execute, with nothing written and no key created by the simulation (design rule 3).
- **PV-P1** stays: provenance decides nothing, and so neither do its shares.

An architecture test (a lint) finds the internal overload with given shares called from tests only.

## Known limits

- A text is not bound to its command (decision 5). Binding it would need the command's id at every read of an approval's
  copies, for a threat (writing to the database) that has easier targets.
- The time bound of PSK20 catches growth that is not linear. It is not a measurement of speed; nothing was measured for
  this spec.

## Not in this spec

- **Rewriting old texts.** Events and audit records are append-only, and old nested texts are readable.
- **Any other personal member.** Each has one person and stays `pd1:`.
- **The reasons of ordinary commands in a person's export.** An export lists events, records and commands, so a reason
  appears only where an approval carries it. The audit records' own reasons are sealed for the person, but the export
  does not list them (open question 3).
- **A temporary limit** until this ships.

## Open questions (with the author's recommendation)

| # | Question | Recommendation |
| --- | --- | --- |
| 1 | No way back to an older version after the deploy (decision 14)? | Yes, with the schema mark. *Villem* |
| 2 | Does a person's export include an approval's reason that names others too (decision 10)? | Yes, in full; a person checks the copy before it is handed over. Leaving it out would hide data we hold about them. *Villem* |
| 3 | Should the export also list the reasons in the audit records? | Yes, as an issue of its own: it is a gap in the right of access that #51 left, not part of #811 |
| 4 | One release or two (decision 14)? | One, while the server runs as a single replica |
| 5 | Keep `pd1:` for one person (decision 1)? | Yes |

## Errata to other documents (in the implementation PR)

- ADR 0024 item 4: texts of several people use `pd2:` with random shares; "no randomness in the kernel's write path" and
  "identical bytes" hold for `pd1:` only. ADR 0028 item 6: "nested in subject order" becomes the shared key, old nested
  texts stay readable; item 10: an approval's fingerprint masks the texts.
- `provenance-and-activity-log.md` section 6: "With several subjects it seals under each in turn" becomes a reference to
  this spec; section 7 *Reason text*: a reason in a sealed form is refused. `personal-data.md` decision 3: the format list
  gains `pd2:`.
- `docs/system/components/Kernel.md` (personal data, provenance, schema 21) and `docs/system/architecture.md`.

## Tests

- `tests/NewDay.Kernel.Tests/PersonalDataSharedCipherTests.cs`: PSK1-PSK6, PSK-P1, PSK-P2; beside it PSK-P3 on
  `ProvenanceSealing.Open`.
- `tests/NewDay.Kernel.Postgres.Tests/Shared/SharedKeyProvenanceScenarios.cs` (both kernels): PSK7-PSK10, PSK14-PSK17,
  PSK19, PSK22, PSK25, PSK26, PSK-P4, PSK-P5. PostgreSQL only: PSK11-PSK13, PSK18, PSK20, PSK21, PSK23, PSK24, PSK28.
- PSK27 in `tests/NewDay.Contracts.Tests/ProvenanceWireTests.cs`, the host's upload tests and `ScheduleReasonTests.cs`.

**Approved tests that change:** the "no ciphertext" check of PV104 (`ProvenanceReviewScenarios.cs`) looks for `pd1:` only
and gains `pd2:`. No assertion is weakened. Tests that pin the nested form of two or more people, if any, are listed in
the PR.
