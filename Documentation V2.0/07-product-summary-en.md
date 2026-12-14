# IBM DEV PRISM-AI — Product Summary

**Proposal: demonstrate how AI can use context from a team's existing tools through MCP. If the demo generates interest, the next step is an internal pilot with volunteer teams.**

## 1. Purpose

Prism demonstrates where we think software development is heading: **AI uses context from the tools teams already work with and applies it in a workflow people can review and control.** MCP (Model Context Protocol) provides access to authorized sources. The demo shows how that connectivity becomes useful in a workflow developers, architects, and managers can all follow.

## 2. What it does today

- **Brings the feature into one easy-to-use web interface.** Once integrations are connected, you can open a GitHub Projects card read through MCP and see its brief, design reference, approved decisions, and, where available, the diff, tests, and pull request. You can stay in Prism for supported tasks and follow links to the original tools when needed.
- **Keeps context beyond the chat.** Decisions and delivery evidence stay linked to the feature. With **Ask Prism**, you can search the registry and check a sample of the repository and board on demand, including without sending data to IBM.
- **Shows an AI-assisted workflow from requirement to review.** In the DishRating demo, you review the plan and inspect the actual diff and test results. Publishing and merging require separate confirmations. **VS Code** remains the place to edit and debug; **Prism** shows the bigger picture: the requirement, decisions, and delivery status.

Today, Prism is a local, single-operator prototype.

## 3. Scaling for internal use

- **Invitation to join the pilot.** If the demo generates interest, invite developers, architects, reviewers, and managers to bring real workflows to a small pilot. Evaluate whether Prism reduces switching between tools and makes it easier to find the context needed for review.
- **A shared workspace with clear roles.** For the multi-user demo, propose sign-in with test accounts seeded in PostgreSQL. An architect or manager configures the project, integrations, and access; developers use the same workspace, comment on work items, and follow reviews. For internal use, evaluate corporate sign-in and project-level permissions.
- **Resources for a robust cloud deployment.** If the pilot demonstrates value, propose allocating engineering time and cloud resources for a team-ready version: an Azure-hosted web app, managed PostgreSQL, project-level access controls, secrets management, audit logging, and monitoring. **Azure Functions** is an option to evaluate for event handling and some background tasks; code execution would need an isolated environment.
- **Project memory and business rule conflict detection.** One example to validate: an approved rule allows half-star ratings, but a new requirement or the code only accepts whole numbers. Prism would point to the sources and revisions so the team could confirm the conflict. Today we have versioned decisions and keyword search in PostgreSQL; semantic retrieval (for example, RAG with `pgvector`) and automated conflict detection are future work.

**What we’re asking for after the demo:** identify one or two volunteer teams and one workflow per team to try. The pilot results will inform whether to invest in a broader rollout.
