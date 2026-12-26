import assert from "node:assert/strict";
import test from "node:test";
import { RollingBandwidthMeter } from "./rolling-bandwidth.js";

test("traffic buckets roll over, including long idle gaps", () => {
  const meter = new RollingBandwidthMeter(1000);
  for (let i = 0; i < 10000; i++) meter.recordBytes(100, 50);
  meter.recordBytes(42, 200);
  assert.equal(meter.getSnapshot(1050).totalBytesInWindow, 1000042);
  assert.equal(meter.getSnapshot(1100).totalBytesInWindow, 42);
  assert.equal(meter.getSnapshot(50000).totalBytesInWindow, 0);
});
