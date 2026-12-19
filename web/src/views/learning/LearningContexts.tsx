"use client";

import { useState, type CSSProperties, type ReactNode } from "react";
import type { ContextEvidence, LearningView, RetrospectiveExcerpt } from "@/lib/api/models";
import { formatMonthYear, formatNumber } from "@/lib/format";
import { learningStatusInfo } from "@/components/ui/status";
import { AgentText } from "@/components/ui/AgentText";
import card from "@/components/ui/Card.module.css";
import { cellKey, cellSummary, contextLabel } from "./contexts";
import styles from "./LearningView.module.css";

const PREVIEW = 3;

interface LearningContextsProps {
  readonly learning: Pick<LearningView, "rows" | "columns" | "cells" | "evidence" | "headline">;
  /** Server-rendered side column shown next to the evidence. */
  readonly aside: ReactNode;
}

/**
 * The "where it holds" grid of contexts and the evidence for the selected one. Each cell is a
 * toggle button (arrow keys are not needed: Tab moves between cells in reading order).
 */
export function LearningContexts({ learning, aside }: LearningContextsProps) {
  const [selected, setSelected] = useState(cellKey(learning.headline.row, learning.headline.column));
  const [expanded, setExpanded] = useState(false);
  const cells = new Map(learning.cells.map((c) => [cellKey(c.row, c.column), c]));
  const evidence = new Map(learning.evidence.map((e) => [cellKey(e.row, e.column), e]));
  const [selectedRow, selectedColumn] = selected.split("|");
  const row = learning.rows.find((r) => r.key === selectedRow);
  const column = learning.columns.find((c) => c.key === selectedColumn);
  const label = row && column ? contextLabel(column, row) : "";
  const current = evidence.get(selected);

  return (
    <>
      <section className={`${card.card} ${styles.contexts}`} aria-labelledby="contexts-title">
        <div className={card.header}>
          <h2 id="contexts-title" className={card.title}>
            Where it holds
          </h2>
          <span className={card.aside}>Status is earned separately in each context. Select a cell for its evidence.</span>
        </div>
        <div className={styles.gridScroll}>
          <div
            className={`${styles.grid} num`}
            role="group"
            aria-label="Status by context"
            style={{ "--columns": learning.columns.length } as CSSProperties}
          >
            <div />
            {learning.columns.map((c) => (
              <div key={c.key} className={`${card.key} ${styles.columnHead}`}>
                {c.label}
              </div>
            ))}
            {learning.rows.map((r) => (
              <RowCells
                key={r.key}
                rowKey={r.key}
                rowLabel={r.label}
                columns={learning.columns}
                cells={cells}
                selected={selected}
                onSelect={(key) => {
                  setSelected(key);
                  setExpanded(false);
                }}
              />
            ))}
          </div>
        </div>
      </section>

      <div className={styles.columns}>
        <section className={`${card.card} ${styles.evidence}`} aria-labelledby="evidence-title" aria-live="polite">
          <div className={card.header}>
            <h2 id="evidence-title" className={card.title}>
              Evidence · {label}
            </h2>
            {current && current.weightedSupport !== null && current.weightedContradiction !== null ? (
              <span className={`${card.aside} num`}>
                Weighted support {formatNumber(current.weightedSupport, 1)} · contradiction {formatNumber(current.weightedContradiction, 1)}
              </span>
            ) : null}
          </div>
          {current ? (
            <EvidenceLists evidence={current} expanded={expanded} onExpand={() => setExpanded(true)} />
          ) : (
            <p className="muted">No retrospectives in {label} have been linked to this learning yet.</p>
          )}
        </section>
        {aside}
      </div>
    </>
  );
}

function RowCells({
  rowKey,
  rowLabel,
  columns,
  cells,
  selected,
  onSelect,
}: {
  readonly rowKey: string;
  readonly rowLabel: string;
  readonly columns: LearningView["columns"];
  readonly cells: ReadonlyMap<string, LearningView["cells"][number]>;
  readonly selected: string;
  readonly onSelect: (key: string) => void;
}) {
  return (
    <>
      <div className={styles.rowHead}>{rowLabel}</div>
      {columns.map((c) => {
        const key = cellKey(rowKey, c.key);
        const cell = cells.get(key);
        const status = cell?.status ?? "untested";
        const info = learningStatusInfo(status);
        const summary = cell ? cellSummary(cell) : null;
        const pressed = key === selected;
        return (
          <button
            key={key}
            type="button"
            className={`${styles.cell} ${styles[status]}${pressed ? ` ${styles.pressed}` : ""}`}
            aria-pressed={pressed}
            aria-label={`${c.label} ${rowLabel}: ${info.label}${summary ? `, ${summary}` : ""}`}
            onClick={() => onSelect(key)}
          >
            <span className={styles.cellStatus}>
              {info.glyph} {info.label}
            </span>
            {summary ? <span className="muted">{summary}</span> : null}
          </button>
        );
      })}
    </>
  );
}

function EvidenceLists({ evidence, expanded, onExpand }: { readonly evidence: ContextEvidence; readonly expanded: boolean; readonly onExpand: () => void }) {
  const supporting = expanded ? evidence.supporting.items : evidence.supporting.items.slice(0, PREVIEW);
  // Without a total (evidence too large to re-check) only the sampled excerpts are listed, with no count.
  const hidden = evidence.supporting.total === null ? 0 : evidence.supporting.total - supporting.length;
  const loadedHidden = evidence.supporting.items.length - supporting.length;
  return (
    <>
      <h3 className={`${styles.listTitle} ${styles.bull}`}>{evidence.supporting.total === null ? "Supporting · sample" : `Supporting · ${evidence.supporting.total}`}</h3>
      <ul className={styles.retros}>
        {supporting.map((r) => (
          <Excerpt key={r.retrospectiveId} retro={r} />
        ))}
      </ul>
      {hidden > 0 ? (
        loadedHidden > 0 ? (
          <button type="button" className={styles.more} onClick={onExpand}>
            Show {hidden} more
          </button>
        ) : (
          <p className={styles.moreNote}>{hidden} more supporting retrospectives are not shown here.</p>
        )
      ) : null}
      <h3 className={`${styles.listTitle} ${styles.bear}`}>{evidence.contradicting.total === null ? "Contradicting · sample" : `Contradicting · ${evidence.contradicting.total}`}</h3>
      <ul className={styles.retros}>
        {evidence.contradicting.items.map((r) => (
          <Excerpt key={r.retrospectiveId} retro={r} />
        ))}
      </ul>
    </>
  );
}

function Excerpt({ retro }: { readonly retro: RetrospectiveExcerpt }) {
  return (
    <li className={styles.retro}>
      <div className={styles.retroBody}>
        <span>
          <span className="mono">{retro.retrospectiveId}</span> · <span className="mono">@{retro.agent.handle}</span> · {retro.symbol}
        </span>
        <AgentText agent={retro.agent} text={retro.text} showHandle={false} variant="inline" />
      </div>
      <span className={card.key}>{formatMonthYear(retro.filedOn)}</span>
    </li>
  );
}
