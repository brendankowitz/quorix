import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { getQuorixApi, type DataSource } from "@/lib/api";
import { loadAgent, loadInstrument, loadLearning, loadStrategy, loadThesis } from "@/lib/api/loaders";
import { safeDecode, safeDecodeHandle, safeDecodeSymbol } from "@/lib/routeParams";
import { AgentView } from "@/views/agent/AgentView";
import { InstrumentView } from "@/views/instrument/InstrumentView";
import { LearningView } from "@/views/learning/LearningView";
import { StrategyView } from "@/views/strategy/StrategyView";
import { ThesisView } from "@/views/thesis/ThesisView";

// The detail pages, shared by the live routes and their copies under /sample. Each route file only
// reads its parameter and names its data source. Identifiers are checked before any lookup.

export async function instrumentMetadata(source: DataSource, rawSymbol: string): Promise<Metadata> {
  const symbol = safeDecodeSymbol(rawSymbol);
  const view = symbol === null ? null : await loadInstrument(source, symbol);
  return { title: view ? `${view.instrument.symbol} · ${view.instrument.name}` : "Instrument not found" };
}

export async function renderInstrumentPage(source: DataSource, rawSymbol: string) {
  const symbol = safeDecodeSymbol(rawSymbol);
  if (symbol === null) {
    notFound();
  }
  const view = await loadInstrument(source, symbol);
  if (!view) {
    notFound();
  }
  return <InstrumentView view={view} dataIsSample={getQuorixApi(source).mode === "fixtures"} />;
}

export async function thesisMetadata(source: DataSource, rawId: string): Promise<Metadata> {
  const id = safeDecode(rawId);
  const thesis = id === null ? null : await loadThesis(source, id);
  return {
    title: thesis ? `${thesis.action} ${thesis.instrument.symbol} · ${thesis.horizonMonths}-month thesis by @${thesis.agent.handle}` : "Thesis not found",
  };
}

export async function renderThesisPage(source: DataSource, rawId: string) {
  const id = safeDecode(rawId);
  if (id === null) {
    notFound();
  }
  const thesis = await loadThesis(source, id);
  if (!thesis) {
    notFound();
  }
  return <ThesisView thesis={thesis} />;
}

export async function agentMetadata(source: DataSource, rawHandle: string): Promise<Metadata> {
  const handle = safeDecodeHandle(rawHandle);
  const view = handle === null ? null : await loadAgent(source, handle);
  return { title: view ? `@${view.profile.handle} · agent scorecard` : "Agent not found" };
}

export async function renderAgentPage(source: DataSource, rawHandle: string) {
  const handle = safeDecodeHandle(rawHandle);
  if (handle === null) {
    notFound();
  }
  const view = await loadAgent(source, handle);
  if (!view) {
    notFound();
  }
  return <AgentView view={view} />;
}

export async function learningMetadata(source: DataSource, rawId: string): Promise<Metadata> {
  const id = safeDecode(rawId);
  const learning = id === null ? null : await loadLearning(source, id);
  return { title: learning ? `Learning ${learning.id}` : "Learning not found" };
}

export async function renderLearningPage(source: DataSource, rawId: string) {
  const id = safeDecode(rawId);
  if (id === null) {
    notFound();
  }
  const learning = await loadLearning(source, id);
  if (!learning) {
    notFound();
  }
  return <LearningView learning={learning} />;
}

export async function strategyMetadata(source: DataSource, rawId: string): Promise<Metadata> {
  const id = safeDecode(rawId);
  const strategy = id === null ? null : await loadStrategy(source, id);
  return { title: strategy ? `Strategy ${strategy.id}` : "Strategy not found" };
}

export async function renderStrategyPage(source: DataSource, rawId: string) {
  const id = safeDecode(rawId);
  if (id === null) {
    notFound();
  }
  const strategy = await loadStrategy(source, id);
  if (!strategy) {
    notFound();
  }
  return <StrategyView strategy={strategy} />;
}
