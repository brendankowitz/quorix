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
  switch (cell.status) {
    case "adopted":
      return `${formatQuantity(cell.owners, "owner")} · ${formatQuantity(cell.retrospectives, "retro")}`;
    case "hypothesis": {
      const retros = formatQuantity(cell.retrospectives, "retro");
      // A limited tally counts only the votes a read lists: a lower bound, never shown as the total.
      return cell.votesApply > 0 ? `${retros} · ${cell.votesLimited ? "at least " : ""}${formatQuantity(cell.votesApply, "vote")} apply` : retros;
    }
    case "contested":
      return `${cell.supporting} for · ${cell.contradicting} against`;
    case "retired":
      return `${cell.contradicting} against · ${cell.supporting} for`;
    case "untested":
      return cell.assumedToTransfer ? "assumed to transfer" : null;
  }
}
