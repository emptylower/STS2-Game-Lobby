export interface RollingBandwidthSnapshot {
  currentBandwidthMbps: number;
  totalBytesInWindow: number;
  windowMs: number;
}

// Keep the boundary bucket for at most 99 ms beyond the nominal window.
export class RollingBandwidthMeter {
  private readonly windowMs: number;
  private readonly buckets: Float64Array;
  private lastTick = -1;
  private total = 0;

  constructor(windowMs = 30_000) {
    this.windowMs = Math.max(1_000, windowMs);
    this.buckets = new Float64Array(Math.ceil(this.windowMs / 100) + 1);
  }

  recordBytes(bytes: number, now = Date.now()) {
    if (!Number.isFinite(bytes) || bytes <= 0) return;
    this.advance(now);
    const slot = this.lastTick % this.buckets.length;
    this.buckets[slot] = this.buckets[slot]! + bytes;
    this.total += bytes;
  }

  getSnapshot(now = Date.now()): RollingBandwidthSnapshot {
    this.advance(now);
    return {
      currentBandwidthMbps: roundMbps((this.total * 8) / (this.windowMs / 1000) / 1_000_000),
      totalBytesInWindow: this.total,
      windowMs: this.windowMs,
    };
  }

  private advance(now: number) {
    const tick = Math.floor(now / 100);
    if (tick - this.lastTick >= this.buckets.length) {
      this.buckets.fill(0);
      this.total = 0;
      this.lastTick = tick;
    }
    while (this.lastTick < tick) {
      const slot = ++this.lastTick % this.buckets.length;
      this.total -= this.buckets[slot]!;
      this.buckets[slot] = 0;
    }
  }
}

function roundMbps(value: number) {
  return Math.round(value * 100) / 100;
}
