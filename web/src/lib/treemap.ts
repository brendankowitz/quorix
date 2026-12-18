/** A rectangle in the same units as the container passed to {@link squarify}. */
export interface Rect {
  readonly x: number;
  readonly y: number;
  readonly width: number;
  readonly height: number;
}

export interface TreemapCell<T> {
  readonly item: T;
  readonly rect: Rect;
}

/**
 * Squarified treemap layout (Bruls, Huizing and van Wijk, 2000).
 *
 * Every item with a positive weight gets a rectangle whose area is proportional to its weight; the
 * rectangles tile the container exactly and aim for aspect ratios close to 1. Items are laid out in
 * descending weight order, so the largest sit top-left. Items with zero or negative weight are omitted.
 */
export function squarify<T>(items: readonly T[], weight: (item: T) => number, width: number, height: number): TreemapCell<T>[] {
  if (!(width > 0) || !(height > 0)) {
    throw new RangeError("Treemap container must have a positive width and height.");
  }
  const weighted = items.map((item) => ({ item, w: weight(item) })).filter((e) => e.w > 0).sort((a, b) => b.w - a.w);
  const total = weighted.reduce((sum, e) => sum + e.w, 0);
  if (total === 0) {
    return [];
  }
  const scale = (width * height) / total;
  const queue = weighted.map((e) => ({ item: e.item, area: e.w * scale }));

  const cells: TreemapCell<T>[] = [];
  let free: Rect = { x: 0, y: 0, width, height };
  let row: { item: T; area: number }[] = [];

  const worst = (candidate: readonly { area: number }[], side: number): number => {
    const sum = candidate.reduce((s, e) => s + e.area, 0);
    let max = 0;
    let min = Infinity;
    for (const e of candidate) {
      max = Math.max(max, e.area);
      min = Math.min(min, e.area);
    }
    const side2 = side * side;
    const sum2 = sum * sum;
    return Math.max((side2 * max) / sum2, sum2 / (side2 * min));
  };

  const placeRow = (entries: readonly { item: T; area: number }[], last: boolean): void => {
    const sum = entries.reduce((s, e) => s + e.area, 0);
    if (free.width >= free.height) {
      // Column along the left edge of the free space.
      const columnWidth = last ? free.width : sum / free.height;
      let y = free.y;
      entries.forEach((e, i) => {
        const h = i === entries.length - 1 ? free.y + free.height - y : e.area / columnWidth;
        cells.push({ item: e.item, rect: { x: free.x, y, width: columnWidth, height: h } });
        y += h;
      });
      free = { x: free.x + columnWidth, y: free.y, width: free.width - columnWidth, height: free.height };
    } else {
      // Row along the top edge of the free space.
      const rowHeight = last ? free.height : sum / free.width;
      let x = free.x;
      entries.forEach((e, i) => {
        const w = i === entries.length - 1 ? free.x + free.width - x : e.area / rowHeight;
        cells.push({ item: e.item, rect: { x, y: free.y, width: w, height: rowHeight } });
        x += w;
      });
      free = { x: free.x, y: free.y + rowHeight, width: free.width, height: free.height - rowHeight };
    }
  };

  for (const entry of queue) {
    const side = Math.min(free.width, free.height);
    if (row.length === 0 || worst([...row, entry], side) <= worst(row, side)) {
      row.push(entry);
    } else {
      placeRow(row, false);
      row = [entry];
    }
  }
  placeRow(row, true);
  return cells;
}
