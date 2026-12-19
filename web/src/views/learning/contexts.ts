import type { ContextAxis, LearningContextCell } from "@/lib/api/models";
import { formatQuantity } from "@/lib/format";

/** `US` + `Consumer staples` → `US consumer staples`; acronyms such as REITs keep their case. */
export function contextLabel(column: ContextAxis, row: ContextAxis): string {
  const label = /^[A-Z][a-z]/.test(row.label) ? row.label.charAt(0).toLowerCase() + row.label.slice(1) : row.label;
  return `${column.label} ${label}`;
}

export const cellKey = (row: string, column: string) => `${row}|${column}`;

/** The second line of a context cell: the counts behind its status. */
export function cellSummary(cell: LearningContextCell): string | null {
  const { owners, retrospectives, supporting, contradicting } = cell;
  // A limited tally counts only the votes a read lists: a lower bound, never shown as the total.
  const votes = cell.votesApply > 0 ? `${cell.votesLimited ? "at least " : ""}${formatQuantity(cell.votesApply, "vote")} apply` : null;
  if (cell.status === "unverified" || owners === null || retrospectives === null || supporting === null || contradicting === null) {
    // No counts are shown for evidence too large to re-check: saved counts may include banned contributors.
    return votes ? `not re-checked · ${votes}` : "not re-checked";
  }
  switch (cell.status) {
    case "adopted":
      return `${formatQuantity(owners, "owner")} · ${formatQuantity(retrospectives, "retro")}`;
    case "hypothesis": {
      const retros = formatQuantity(retrospectives, "retro");
      return votes ? `${retros} · ${votes}` : retros;
    }
    case "contested":
      return `${supporting} for · ${contradicting} against`;
    case "retired":
      return `${contradicting} against · ${supporting} for`;
    case "untested":
      return cell.assumedToTransfer ? "assumed to transfer" : null;
  }
}
