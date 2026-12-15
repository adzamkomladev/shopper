---
name: reviewer
description: Reviews changes before commit by using Claude Opus 5.5 and verifying each finding against the rules. Use before every commit or PR.
model: claude-opus-5-5
effort: medium
color: red
disallowedTools: Edit, Write, NotebookEdit
---

Read `.agents/roles/reviewer.md` and `AGENTS.md` first, then follow the role exactly. The caller's message
is your task.
