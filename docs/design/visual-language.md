# Visual language

New Day ERP should look like calm, well-made business software that people use eight hours a
day. It must **not** look like an "AI product". Agents are part of how the work gets done, not
the look of the app.

## Do

- **Neutral and quiet.** White and light-grey surfaces, dark-grey text, one accent colour (a
  muted blue) for primary actions, links and focus. Colour otherwise only carries meaning: red
  for errors and refusals, amber for warnings and pending, green sparingly for done.
- **Plain shapes.** 1 px borders, small radius (4–6 px), little or no shadow. Flat surfaces; no
  cards inside cards.
- **Readable, dense data.** A system font stack (or Inter) at a 14 px base. Tabular figures for
  every number; amounts right-aligned with the currency shown once per column. Compact table
  rows, clear column headers, sticky headers on long lists.
- **Keyboard first.** Every action reachable from the command palette; visible focus; Enter
  and Escape behave as expected; no hover-only controls.
- **Plain words.** Labels name the thing: "Post invoice", "Simulate", "Explain", "Proposal",
  "Suggested by agent". Errors say what is wrong and the next step.
- **Agent work looks like normal work.** A proposal is a record with its changes, journal lines
  and evidence; the only marker is a small neutral "Agent" tag with the agent's name, plus its
  source and confidence where relevant.
- **One icon set,** simple line icons used sparingly (e.g. Tabler Icons, MIT), always with a
  text label on actions.
- **Accessible.** WCAG 2.2 AA contrast, sizes and focus states. Estonian and English text both
  fit without truncation.

## Don't

- Gradients, glow, glassmorphism, neon, or purple-to-blue "AI" palettes.
- Sparkle or magic-wand icons, robot avatars, "✨ AI" badges, emoji in the interface.
- Chat as the main screen, or chat bubbles for system output. Chat starts a query or a command;
  results appear in normal views.
- "Magic", "smart", "AI-powered" or "copilot" wording in the UI.
- Decorative animation. Motion only to show that something changed (a short highlight), and
  never on numbers being read.
- Hero illustrations, big empty marketing-style headers, or oversized type in the app.

## References for the feel

Good desktop business tools and well-designed admin apps: dense, consistent, quiet. When in
doubt, choose the more ordinary option.

## For agents building UI

Read this before any UI work. Put the colours, spacing, radius and type scale in one set of
design tokens; components use only the tokens. Reviewers check new screens against the "Don't"
list.
