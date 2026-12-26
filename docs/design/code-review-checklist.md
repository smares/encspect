# Checklist for the code quality review

What the tidying before the final review ([plan.md](../plan.md), "A final review of every implementation") looks for in each project. The short form for every change is in [CLAUDE.md](../../CLAUDE.md), "Simplicity and reuse"; where the two disagree, the short form holds.

The aim is the simplest, clearest and most consistent code that solves the problem, not the fewest lines. Code that is already clear stays as it is.

## How it is done

- **One project at a time,** the largest files first, one pull request per project. The layout in [architecture.md](../architecture.md) is settled first.
- **Reviewing and changing are separate:** a reviewer lists findings with file and line, what is wrong and what it costs the reader; another agent changes the code; the reviewer checks the changes.
- **Each finding names its gain** in simplicity, clarity, reuse or consistency. A matter of taste is not a finding.
- **The whole code is searched first:** for an existing helper before a new one is proposed, and for every caller before a shared one changes.
- **A demonstrable bug** found on the way is a change of its own, with its own test, never hidden in the tidying.

## What must stay the same

- Every golden report and every PCM hash, byte for byte.
- The public API of the host and the core library, the command line, the JSON and CSV output, the finding codes.
- Speed and memory: `DecoderWorkTests` and `MemoryTests` hold, and a decoder or parser that changed is timed before and after on the same files.
- The tests: a test is not weakened, removed or rewritten to fit the new code. A test that depends on a private structure may move with it.

## What to look for

- **Unneeded complexity:** layers, wrappers and indirection without a second use; nested conditions that can return early; state and intermediate values that nothing needs; options nobody sets; clever or very dense expressions.
- **Duplication:** the same logic in several places, helpers written again, several ways of doing one thing. Code is merged only where the responsibility is the same, not where it only looks alike.
- **Structure:** methods and classes that do several jobs; files of 1,500 lines and more; deep nesting; names that do not say what a thing is; one concept under several names.
- **Dead weight:** unused code, parameters and usings; obsolete paths; comments that repeat the code.
- **.NET practice:** types and access as narrow as possible, nullability stated, no needless casts, no exception swallowed, no outdated API where a current one fits.
- **Boundaries:** the dependencies [CLAUDE.md](../../CLAUDE.md) allows, small public surfaces, analysis logic apart from output and interface.
- **Consistency:** the same handling of errors, findings, cancellation, work charges and node building in every format.

## Exceptions

They look like findings and are not.

| Looks like | Why it stays |
|---|---|
| An own function where .NET has one (`DetMath`, hand-written sums, element-wise vectors) | Measurements and lossy decoders give the same result on every platform; the architecture rules in [CLAUDE.md](../../CLAUDE.md) list what is banned. |
| An own implementation where a package exists | No third-party decoders or audio libraries. |
| Similar code in two parsers | Parsers never reference each other. Shared code goes to `Core.Abstractions`, and only where both formats really share the concept, not a coincidence of their syntax. |
| A test script or model that calculates a format again | It is independent on purpose: sharing code with what it checks would repeat the same mistake. |
| Tests that state the expected values in full | A test reads on its own; shared set-up belongs in `Support/`, expected values do not. |
| A check that good input never fails | Damaged and hostile input reaches it. It goes only when a test or a proof from the code before it shows that nothing can. |
| A long method that follows the specification's syntax table | Read beside the specification, in its order, it is clearer whole. |
| A kernel written out, unrolled or split oddly | For speed or for an order of operations that decides the result; a comment says which. |
| Comments that cite a clause, a table or a source | They are the evidence for the code, as are license notices. |
| Long tables | Format data. |
| Two versions of a walk, one of them without output (entropy pass, precheck) | Merged only where neither speed nor memory suffers. |

## Outcome

- Per project: what changed and why, what was looked at and left, what remains for later.
- What a tool can check afterwards is switched on in `.editorconfig` and the build, so it need not be reviewed again.
