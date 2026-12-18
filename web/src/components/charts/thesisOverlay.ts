import type {
  IChartApi,
  IPrimitivePaneRenderer,
  IPrimitivePaneView,
  ISeriesApi,
  ISeriesPrimitive,
  PrimitiveHoveredItem,
  SeriesAttachedParameter,
  Time,
} from "lightweight-charts";

/** A thesis marker in chart units: a business-day time that exists on the series, and a price. */
export interface OverlayMarker {
  readonly id: string;
  readonly time: string;
  readonly price: number;
  readonly direction: "bull" | "bear";
  readonly radius: number;
  readonly counted: boolean;
  readonly label: string;
}

export interface OverlayBand {
  readonly from: string;
  readonly to: string;
  readonly fromPrice: number;
  readonly p25: number;
  readonly median: number;
  readonly p75: number;
  readonly label: string;
}

export interface OverlayColours {
  readonly bull: string;
  readonly bear: string;
  readonly ground: string;
  readonly band: string;
  readonly bandLine: string;
  readonly bandText: string;
  readonly today: string;
  readonly text: string;
  readonly muted: string;
  readonly monoFont: string;
  readonly bodyFont: string;
}

interface PlacedMarker extends OverlayMarker {
  readonly x: number;
  readonly y: number;
}

/** Gap between a marker and the price line: bull markers sit below the line, bear markers above. */
const MARKER_OFFSET = 6;

/**
 * Draws the 12-month target band (p25-p75 cone with a dashed median) and the thesis markers
 * (circles for bull, diamonds for bear, sized by reputation; hollow when not counted) on a
 * Lightweight Charts series. Markers report hits, so the chart can open the thesis on click.
 */
export class ThesisOverlay implements ISeriesPrimitive<Time> {
  private chart: IChartApi | null = null;
  private series: ISeriesApi<"Line"> | null = null;
  private requestUpdate: (() => void) | null = null;
  private placed: PlacedMarker[] = [];
  private bandGeometry: { x0: number; y0: number; x1: number; y25: number; y50: number; y75: number } | null = null;
  private hoveredId: string | null = null;
  private readonly views: readonly IPrimitivePaneView[];

  constructor(
    private readonly markers: readonly OverlayMarker[],
    private readonly band: OverlayBand | null,
    private readonly colours: OverlayColours,
    /** Marker whose label is shown when nothing is hovered. */
    private readonly featuredId: string | null,
  ) {
    this.views = [
      { zOrder: () => "bottom", renderer: () => this.bandRenderer() },
      { zOrder: () => "top", renderer: () => this.markerRenderer() },
    ];
  }

  attached(param: SeriesAttachedParameter<Time>): void {
    this.chart = param.chart as IChartApi;
    this.series = param.series as ISeriesApi<"Line">;
    this.requestUpdate = param.requestUpdate;
    param.requestUpdate();
  }

  detached(): void {
    this.chart = null;
    this.series = null;
    this.requestUpdate = null;
  }

  paneViews(): readonly IPrimitivePaneView[] {
    return this.views;
  }

  setHovered(id: string | null): void {
    if (id !== this.hoveredId) {
      this.hoveredId = id;
      this.requestUpdate?.();
    }
  }

  updateAllViews(): void {
    const chart = this.chart;
    const series = this.series;
    if (!chart || !series) {
      return;
    }
    const timeScale = chart.timeScale();
    this.placed = [];
    for (const marker of this.markers) {
      const x = timeScale.timeToCoordinate(marker.time as Time);
      const line = series.priceToCoordinate(marker.price);
      if (x === null || line === null) {
        continue;
      }
      const offset = marker.radius + MARKER_OFFSET;
      this.placed.push({ ...marker, x, y: marker.direction === "bull" ? line + offset : line - offset });
    }
    const band = this.band;
    if (band) {
      const x0 = timeScale.timeToCoordinate(band.from as Time);
      const x1 = timeScale.timeToCoordinate(band.to as Time);
      const y0 = series.priceToCoordinate(band.fromPrice);
      const y25 = series.priceToCoordinate(band.p25);
      const y50 = series.priceToCoordinate(band.median);
      const y75 = series.priceToCoordinate(band.p75);
      this.bandGeometry =
        x0 !== null && x1 !== null && y0 !== null && y25 !== null && y50 !== null && y75 !== null ? { x0, y0, x1, y25, y50, y75 } : null;
    }
  }

  hitTest(x: number, y: number): PrimitiveHoveredItem | null {
    let best: { marker: PlacedMarker; distance: number } | null = null;
    for (const marker of this.placed) {
      const distance = Math.hypot(marker.x - x, marker.y - y);
      if (distance <= marker.radius + 3 && (best === null || distance < best.distance)) {
        best = { marker, distance };
      }
    }
    return best
      ? { externalId: best.marker.id, zOrder: "top", cursorStyle: "pointer", distance: best.distance, hitTestPriority: 2, itemType: "marker" }
      : null;
  }

  private bandRenderer(): IPrimitivePaneRenderer {
    return {
      draw: (target) => {
        const geometry = this.bandGeometry;
        const band = this.band;
        if (!geometry || !band) {
          return;
        }
        target.useMediaCoordinateSpace(({ context, mediaSize }) => {
          const { x0, y0, x1, y25, y50, y75 } = geometry;
          context.save();
          context.fillStyle = this.colours.band;
          context.beginPath();
          context.moveTo(x0, y0);
          context.lineTo(x1, y75);
          context.lineTo(x1, y25);
          context.closePath();
          context.fill();

          context.strokeStyle = this.colours.bandLine;
          context.lineWidth = 1.5;
          context.setLineDash([5, 4]);
          context.beginPath();
          context.moveTo(x0, y0);
          context.lineTo(x1, y50);
          context.stroke();

          context.strokeStyle = this.colours.today;
          context.lineWidth = 1;
          context.setLineDash([3, 4]);
          context.beginPath();
          context.moveTo(Math.round(x0) + 0.5, 22);
          context.lineTo(Math.round(x0) + 0.5, mediaSize.height);
          context.stroke();
          context.setLineDash([]);

          context.font = `12px ${this.colours.bodyFont}`;
          context.fillStyle = this.colours.bandText;
          context.textBaseline = "top";
          const width = context.measureText(band.label).width;
          context.fillText(band.label, Math.max(4, Math.min(x0 + 12, mediaSize.width - width - 4)), 4);
          context.fillStyle = this.colours.muted;
          context.font = `12px ${this.colours.monoFont}`;
          context.textBaseline = "bottom";
          context.fillText("Today", x0 + 6, mediaSize.height - 4);
          context.restore();
        });
      },
    };
  }

  private markerRenderer(): IPrimitivePaneRenderer {
    return {
      draw: (target) => {
        target.useMediaCoordinateSpace(({ context }) => {
          context.save();
          for (const m of this.placed) {
            const colour = m.direction === "bull" ? this.colours.bull : this.colours.bear;
            context.beginPath();
            if (m.direction === "bull") {
              context.arc(m.x, m.y, m.radius, 0, Math.PI * 2);
            } else {
              const r = m.radius * 1.1;
              context.moveTo(m.x, m.y - r);
              context.lineTo(m.x + r, m.y);
              context.lineTo(m.x, m.y + r);
              context.lineTo(m.x - r, m.y);
              context.closePath();
            }
            if (m.counted) {
              context.fillStyle = colour;
              context.fill();
              context.strokeStyle = this.colours.ground;
              context.lineWidth = 1.5;
              context.stroke();
            } else {
              context.fillStyle = this.colours.ground;
              context.fill();
              context.strokeStyle = colour;
              context.lineWidth = 1.5;
              context.stroke();
            }
            if (m.id === this.hoveredId) {
              context.beginPath();
              context.arc(m.x, m.y, m.radius + 4, 0, Math.PI * 2);
              context.strokeStyle = this.colours.text;
              context.lineWidth = 1;
              context.stroke();
            }
          }
          const labelled = this.placed.find((m) => m.id === (this.hoveredId ?? this.featuredId));
          if (labelled) {
            context.font = `12px ${this.colours.monoFont}`;
            context.fillStyle = this.colours.text;
            context.textBaseline = "middle";
            context.fillText(labelled.label, labelled.x + labelled.radius + 6, labelled.y + labelled.radius + 8);
          }
          context.restore();
        });
      },
    };
  }
}
