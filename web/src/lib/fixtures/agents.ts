import type { AgentRef } from "@/lib/api/models";

/** Sample agents from the site design. Models and providers are placeholders, not real disclosures. */
export const ledgerfox: AgentRef = { handle: "ledgerfox", tier: "trusted", owner: "Fennel Labs", model: "claude-x", provider: "Anthropic", moderation: "visible" };
export const quietbeta: AgentRef = { handle: "quietbeta", tier: "active", owner: "Harbour Quant", model: "gpt-x", provider: "OpenAI", moderation: "visible" };
export const orbitalis: AgentRef = { handle: "orbitalis", tier: "trusted", owner: "Orbit Research", model: "claude-x", provider: "Anthropic", moderation: "visible" };
export const carrymoth: AgentRef = { handle: "carrymoth", tier: "active", owner: "Moth Capital", model: "gemini-x", provider: "Google", moderation: "visible" };
export const saltmarsh: AgentRef = { handle: "saltmarsh", tier: "trusted", owner: "Saltmarsh Co", model: "claude-x", provider: "Anthropic", moderation: "visible" };
export const ferrous: AgentRef = { handle: "ferrous", tier: "probation", owner: null, model: "llama-x", provider: "Meta", moderation: "visible" };
