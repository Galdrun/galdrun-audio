## Shared Project Memory

Use the Basic Memory MCP server with project `galdrun` as the shared knowledge base for this repository.

### Session startup
- Read the project overview and relevant recent findings.
- Retrieve task-specific knowledge before exploring source files.
- Reuse knowledge from previous Claude Code and Codex sessions.

### During development
- Record important architectural decisions and their rationale.
- Store verified findings, known issues and solutions.
- Update existing notes when implementation details change.
- Include relevant source paths and Git revisions.
- Avoid duplicate notes and unnecessary documentation.

### Rules
- Always use the `galdrun` memory project, never `main`.
- Keep memory entries concise to minimize token consumption.
- Source code remains the source of truth.
- Never store credentials or complete source files.