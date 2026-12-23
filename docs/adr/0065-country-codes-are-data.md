# ADR 0065: The list of all country codes is data in the core

Status: accepted by the orchestrator (issue #903; spec [parties](../specs/slice-4/parties.md), section 8). Date: 2026-12-23.

**Problem.** A customer's country was checked for shape only, so `UK` or `XX` could be stored. To check it, the core needs the
codes of all countries. Design rule 8 says that the core never mentions a country code, and an architecture test enforces it.

**Decision.**
- *The core carries the list of all countries as data.* `src/NewDay.Modules.Finance/country-codes.txt` has the codes of ISO
  3166-1 alpha-2, from the public-domain time zone database, and `XK`, which is not in ISO but in common use. The platform's
  own culture data is not used: it differs between machines, and a check must give the same answer everywhere.
- *No code is treated specially.* The rule is about behaviour: the core must not act differently for one country. The code
  asks only whether a code is on the list. Three lines give the right code for one often written instead (`UK`, `XI`, `EL`);
  they only fill the hint of a refusal.
- *The file is the one exception, by name,* in `CountryNeutralityTests`. The test still reads every other text file of the
  core and all its source. Another exception needs a decision of its own.
- *Modules add codes; they cannot take one away.* A module returns its codes and the core makes the union.

**Consequences.** When ISO changes the list, the file is replaced and the release and date in it are changed. A code taken off
the list is refused only where it is entered or changed; what is stored stays and is found by the lists' filter.
