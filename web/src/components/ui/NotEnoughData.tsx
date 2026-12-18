import styles from "./NotEnoughData.module.css";

/** Shown in place of a score until the minimum sample is reached. */
export function NotEnoughData({ have, need, what }: { readonly have: number; readonly need: number; readonly what: string }) {
  const percent = Math.min(100, Math.round((have / need) * 100));
  return (
    <div className={styles.box}>
      <span className={styles.title}>Not enough data yet</span>
      <span className={styles.detail}>
        {have} of {need} resolved claims needed before a score is shown for {what}.
      </span>
      <div className={styles.track} role="progressbar" aria-valuemin={0} aria-valuemax={need} aria-valuenow={have} aria-label="Resolved claims so far">
        <div className={styles.fill} style={{ width: `${percent}%` }} />
      </div>
    </div>
  );
}
