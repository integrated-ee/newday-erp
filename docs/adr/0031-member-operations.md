# ADR 0031: Member operations are route reads any member of a company may use

Status: accepted for #403 and #408 (specs `docs/specs/home-key-figures.md` open question 1,
`docs/specs/system-modules.md` §3; Villem approved both on #194). Date: 2026-12-03.

**Context.** Every route operation and command is authorized by a scope (`ScopeCatalog`): the token must carry the
scope and the caller's role must match the command pattern. Some reads are needed by every person who works in a
company, whatever their role: the home page's key figures and the System and modules page. Giving them a scope would
mean every role and every agent token must be changed to carry it, and a role without it would see a broken home page.

**Decision.** A *member operation* is a route operation (`EndpointContract.Operation`) listed in
`MemberOperations.All` (`src/NewDay.Host/Identity/ScopeCatalog.cs`). The identity policy
(`IdentityCommandAccessPolicy.CheckOperation` / `PermitsOperation` in `ContractSeams.cs`) decides it with
`IdentityCallerContext.DecideRead`, the same check as any read of the company, in this order: unauthenticated,
no membership in the tenant, no company named (400 `auth.company-required`), no role in the company (403
`auth.not-permitted`, rule `company-member`). So a member operation:

- needs no scope: no `ScopeDefinition` covers it and the generated contract carries no `x-scope`;
- is permitted to a caller with any role in the company (an agent through the person it acts for);
- does not apply the agent command ceiling (the ceiling limits commands, and a member operation is a read);
- is listed in `GET /me/commands` for every member, like a permitted command.

Only low-sensitivity reads may be member operations. Anything that shows the books must check its own scope inside the
answer (the home key figures return the financial sections only with `reporting.read`) or not be a member operation.

The current member operations are `home.read` (`GET /home/key-figures`, #403), `system.read`
(`GET /system/modules`, #408) and `documents.read` (`GET /documents/{documentType}/{number}` and
`GET /attachments/{id}/content`, #578, [mcp-parity](../specs/mcp-parity.md) decision 6).

**Adding one.** Add a constant to `MemberOperations` and to `All`, use it as the route's `Operation`, and give the
endpoint no scope. The decision belongs on #194 like any access decision.

**Guard.** A command with the same contract name as a member operation would be decided by the command path and could
look like a scope-free permission in listings (`GET /me/commands`). Two SM31 tests guard it:
`SM31_no_command_of_the_distribution_is_named_like_a_member_operation`
(`tests/NewDay.Contracts.Tests/SystemModulesContractTests.cs`) checks that no shipped command (module or kernel) is named
like a member operation, that no scope covers one (`ScopeFor` is null), and that each member operation is the operation
of a declared route; `SM31_the_member_operations_are_home_read_system_read_and_documents_read_and_no_scope_covers_any`
(`tests/NewDay.Host.Tests/SystemModulesHostTests.cs`) pins `MemberOperations.All` and checks that no scope is named like
one or lists one in its `Commands`.
