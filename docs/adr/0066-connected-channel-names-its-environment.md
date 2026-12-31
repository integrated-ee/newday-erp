# 0066: The module that connects an e-invoice channel names its environment

**Status:** accepted, 31 Dec 2026 (#84)

## Context

A country pack describes a channel (`EInvoiceChannelInfo`), and since #925 the description must name the environment. A hoster's
own module may connect a channel that a pack already describes (`docs/specs/e-invoice-channel-seams.md`, decision 35). The
Estonian pack describes `ee-operator` as `local`, the environment of its stand-in. A connection to an operator's `test` or
`live` service then differs from the description, and the server refuses to start (ES29w9). So decision 35 could not be used for
the one channel it was written for.

## Decision

1. **A later module's description of a channel replaces an earlier one with the same code.** The channel keeps its place in the
   list. Additional modules come after the shipped ones, so a hoster's module can say `test` or `live`. Handlers and workers use
   the same rule.
2. **The workers read the descriptions when the server's services are first used,** not while they are being registered. A module
   learns its settings in `AddServices`, and the e-invoicing module's own `AddServices` runs before that of an additional module.
3. A module's descriptions do not change after its `AddServices` has returned. Handlers stay deterministic: the environment is
   recorded in the event.

The check at start stays as it is: description and connection must name the same environment.

## Rejected

- **A setting that the Estonian pack reads.** Packs are pure and get no configuration.
- **Taking the environment from the connection only.** Handlers record it and have no access to connections.
- **A new channel code for the real operator.** Every company's setup would have to change, and the pack's defaults would name the
  stand-in.

## Consequences

`migrate` does not call `AddServices`, so there the pack's description stands. Nothing reads it there.
