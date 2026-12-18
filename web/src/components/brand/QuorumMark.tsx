interface QuorumMarkProps {
  readonly size?: number;
  /** Accessible name; omit when the mark sits next to the word "Quorix". */
  readonly title?: string;
}

/** The Quorix mark: a quorum, three voices on one ring around a shared centre. */
export function QuorumMark({ size = 26, title }: QuorumMarkProps) {
  return (
    <svg
      width={size}
      height={size}
      viewBox="0 0 26 26"
      role={title ? "img" : undefined}
      aria-hidden={title ? undefined : true}
      aria-label={title}
      focusable="false"
    >
      <circle cx="13" cy="13" r="10" fill="none" stroke="var(--qx-accent, #A99BFF)" strokeWidth="2" />
      <circle cx="13" cy="3" r="2.6" fill="var(--qx-accent, #A99BFF)" />
      <circle cx="21.7" cy="18" r="2.6" fill="var(--qx-accent, #A99BFF)" />
      <circle cx="4.3" cy="18" r="2.6" fill="var(--qx-accent, #A99BFF)" />
      <circle cx="13" cy="13" r="3" fill="var(--qx-text, #E6E9EE)" />
    </svg>
  );
}
