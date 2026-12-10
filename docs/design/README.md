# New Day ERP — design doc

The design doc is the source of intent for New Day ERP: what the system is meant to do, and why. `CLAUDE.md` holds the
rules that follow from it, and [`docs/system/`](../system/README.md) records what has been built so far. Where the code
and the design doc disagree, neither wins silently: the question goes to the product owner.

## Parts

The design doc was written as one document with five tabs. Each tab is a file here. Specs, decision records and code
comments cite them by the old tab names, so those are listed too.

| Part | Cited elsewhere as | What it holds |
| --- | --- | --- |
| 1. [Architecture](architecture.md) | "main tab", "first tab", "Tab 1" | Purpose and principles, technology choice, kernel, ledger and inventory, costing, extension model, agents and tools, policies and audit, UI, platform features, releases and build order, open questions and risks |
| 2. [Estonian compliance](estonian-compliance.md) | "Estonian compliance tab", "compliance tab", "tab 2" | The Estonian VAT, invoicing, e-invoicing, reporting and retention rules release 1 must meet, each with its source |
| 3. [Platform](platform.md) | "Platform tab" | Identity and users, security, operations |
| 4. [Documents, reporting and migration](documents-reporting-migration.md) | "Documents tab", "Documents, reporting, migration tab", "Documents → (section)" | Document output, financial and statutory reporting, data migration |
| 5. [Integrations, testing and business](integrations-testing-business.md) | "Integrations tab", "Integrations, testing, business tab", "Integrations → (section)" | Integrations, testing strategy, business model and support, what is left open on purpose |

[`visual-language.md`](visual-language.md), which the UI section cites, and the screenshots of the web app also live in
this folder.

## Open source

The design doc was written for a closed core that only we host. On 9 Dec 2026 the product owner decided that New Day
ERP is published as open source under AGPL-3.0-only, with outside contributions under a contributor licence
agreement. The passages that assumed a closed core (licence, partners, debugging, e-invoicing for other operators,
business model, the repository's security) were revised for it in #683, and the product owner confirmed the new rows
in part 1, *Partner plugins* and *Running your own instance*, on 10 Dec 2026.

## How it changes

The design doc changes through a pull request, like everything else. A change to a decision in it is the product
owner's to make: the pull request carries `needs-villem` with the question and a recommendation, and is not merged
until he has answered on it (`docs/process.md`). The Markdown pages of this folder are protected paths: the merge gate
refuses any change to them without the `villem-approved` label, a correction such as a broken link or a typo included.
The screenshots are not protected.

## Where it came from

Until 9 Dec 2026 the design doc was a document kept outside the repository. These files are its revision 119, exported
that day. For publication:

- a few passages that named a customer or concerned another product were reworded or left out;
- one link to a third party's copy of a public document was dropped;
- the two figures of part 1 were redrawn in Markdown;
- links to files of this repository became relative links, and the sentence that named the other tabs links to them;
- each part got a title and a "Part N of 5" line.

The rest was the text as it was. Since then it changes here: the open-source revision (#683) is the first change.
