import { RelayProcess } from "./relay-process.js";
import { once } from "node:events";
import assert from "node:assert/strict";
import dgram from "node:dgram";
import test from "node:test";
import { setTimeout as sleep } from "node:timers/promises";
import { RoomRelayManager } from "./relay.js";

const MAGIC = Buffer.from("STS2R1", "ascii");

test("relay manager does not start cleanup interval until start()", () => {
  const createdIntervals: NodeJS.Timeout[] = [];
  const realSetInterval = globalThis.setInterval;
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  (globalThis as any).setInterval = ((...args: Parameters<typeof setInterval>) => {
    const timer = realSetInterval(...args);
    createdIntervals.push(timer);
    return timer;
  }) as typeof setInterval;

  let manager: RoomRelayManager | undefined;
  try {
    manager = new RoomRelayManager(
      {
        bindHost: "127.0.0.1",
        portStart: 43110,
        portEnd: 43110,
        hostIdleMs: 5_000,
        clientIdleMs: 5_000,
      },
      () => {},
    );
    assert.equal(createdIntervals.length, 0, "constructor must not create cleanup interval");
    manager.start();
    assert.equal(createdIntervals.length, 1, "start() must create cleanup interval once");
    manager.start();
    assert.equal(createdIntervals.length, 1, "start() is idempotent");
  } finally {
    (globalThis as typeof globalThis & { setInterval: typeof setInterval }).setInterval = realSetInterval;
    for (const timer of createdIntervals) {
      clearInterval(timer);
    }
    manager?.close();
  }
});

test("relay traffic snapshot reports active sessions and bytes in window", async () => {
  const manager = new RoomRelayManager(
    {
      bindHost: "127.0.0.1",
      portStart: 43100,
      portEnd: 43100,
      hostIdleMs: 5_000,
      clientIdleMs: 5_000,
    },
    () => {},
  );
  manager.start();

  const endpoint = await manager.allocateRoom("room-test", "token-test", "127.0.0.1");
  assert.ok(endpoint);

  const hostSocket = dgram.createSocket("udp4");
  const clientSocket = dgram.createSocket("udp4");

  try {
    await bindSocket(hostSocket);
    await bindSocket(clientSocket);

    await sendBuffer(hostSocket, buildHostRegister("token-test"), endpoint!.port, endpoint!.host);
    await sleep(80);

    let snapshot = manager.getTrafficSnapshot();
    assert.equal(snapshot.activeRooms, 1);
    assert.equal(snapshot.activeHosts, 1);
    assert.equal(snapshot.activeClients, 0);
    assert.ok(snapshot.totalBytesInWindow > 0);

    // Keep the same 160 KiB workload without relying on IP fragmentation.
    const payload = Buffer.alloc(1_024, 0x42);
    for (let index = 0; index < 160; index += 1) {
      await sendBuffer(clientSocket, payload, endpoint!.port, endpoint!.host);
    }

    await sleep(120);
    snapshot = manager.getTrafficSnapshot();
    assert.equal(snapshot.activeRooms, 1);
    assert.equal(snapshot.activeHosts, 1);
    assert.equal(snapshot.activeClients, 1);
    assert.ok(snapshot.totalBytesInWindow > payload.byteLength);
    assert.ok(snapshot.currentBandwidthMbps > 0);
    assert.ok(snapshot.inboundMbps > 0);
    assert.ok(snapshot.outboundMbps > 0);
    assert.ok(snapshot.currentBandwidthMbps > snapshot.outboundMbps);
  } finally {
    hostSocket.close();
    clientSocket.close();
    manager.close();
  }
});

function buildHostRegister(token: string) {
  const tokenBuffer = Buffer.from(token, "utf8");
  const message = Buffer.alloc(MAGIC.length + 3 + tokenBuffer.length);
  MAGIC.copy(message, 0);
  message.writeUInt8(1, MAGIC.length);
  message.writeUInt16BE(tokenBuffer.length, MAGIC.length + 1);
  tokenBuffer.copy(message, MAGIC.length + 3);
  return message;
}

function bindSocket(socket: dgram.Socket) {
  return new Promise<void>((resolve, reject) => {
    const onError = (error: Error) => {
      socket.off("listening", onListening);
      reject(error);
    };
    const onListening = () => {
      socket.off("error", onError);
      resolve();
    };
    socket.once("error", onError);
    socket.once("listening", onListening);
    socket.bind(0, "127.0.0.1");
  });
}

function sendBuffer(socket: dgram.Socket, payload: Buffer, port: number, host: string) {
  return new Promise<void>((resolve, reject) => {
    socket.send(payload, port, host, (error) => {
      if (error) {
        reject(error);
        return;
      }

      resolve();
    });
  });
}

test("failed bind never advertises a relay and releases its reservation", async () => {
  const blocker = dgram.createSocket("udp4");
  await bindSocket(blocker);
  const port = blocker.address().port;
  const manager = new RoomRelayManager({
    bindHost: "127.0.0.1", portStart: port, portEnd: port, hostIdleMs: 5000, clientIdleMs: 5000,
  }, () => {});
  try {
    const failed = await manager.allocateRoom("first", "token", "127.0.0.1");
    assert.equal(failed, null);
    assert.equal(manager.getRoomStatus("first").hasSession, false);
  } finally {
    await new Promise<void>(resolve => blocker.close(() => resolve()));
    manager.removeRoom("first");
  }
  try {
    assert.equal((await manager.allocateRoom("second", "token", "127.0.0.1"))?.port, port);
  } finally {
    manager.close();
  }
});

test("isolated relay forwards UDP and releases its port on shutdown", { timeout: 10000 }, async () => {
  const host = dgram.createSocket("udp4");
  const client = dgram.createSocket("udp4");
  const probe = dgram.createSocket("udp4");
  await bindSocket(probe);
  const port = probe.address().port;
  await new Promise<void>(resolve => probe.close(() => resolve()));
  const manager = new RelayProcess({
    bindHost: "127.0.0.1", portStart: port, portEnd: port, hostIdleMs: 5000, clientIdleMs: 5000,
  }, () => {});
  try {
    manager.start();
    await bindSocket(host);
    await bindSocket(client);
    const endpoint = await manager.allocateRoom("room", "token", "127.0.0.1");
    assert.equal(endpoint?.port, port);
    await sendBuffer(host, buildHostRegister("token"), port, "127.0.0.1");
    for (let i = 0; i < 100 && !manager.getRoomStatus("room").hasActiveHost; i++) await sleep(20);
    assert.ok(manager.getRoomStatus("room").hasActiveHost);
    const received = once(host, "message", { signal: AbortSignal.timeout(2000) });
    const payload = Buffer.from("relay-check");
    await sendBuffer(client, payload, port, "127.0.0.1");
    const [packet] = await received;
    assert.ok(packet.subarray(-payload.length).equals(payload));

    const worker = manager["child"]!;
    const stopped = once(worker, "close");
    worker.kill();
    await stopped;
    assert.equal(manager.getRoomStatus("room").hasActiveHost, false);
    for (let i = 0; i < 200 && !manager.getRoomStatus("room").hasSession; i++) await sleep(25);
    assert.equal(manager.getRoomEndpoint("room", "127.0.0.1")?.port, port);
    await sendBuffer(host, buildHostRegister("token"), port, "127.0.0.1");
    for (let i = 0; i < 100 && !manager.getRoomStatus("room").hasActiveHost; i++) await sleep(20);
    assert.ok(manager.getRoomStatus("room").hasActiveHost);
  } finally {
    host.close();
    client.close();
    await manager.close();
  }
  const check = dgram.createSocket("udp4");
  try {
    check.bind(port, "127.0.0.1");
    await once(check, "listening");
  } finally {
    check.close();
  }
});

test("relay preserves the wire header, client identity, payload and idle eviction", async () => {
  const host = dgram.createSocket("udp4");
  const clients = [dgram.createSocket("udp4"), dgram.createSocket("udp4")];
  const probe = dgram.createSocket("udp4");
  await bindSocket(probe);
  const port = probe.address().port;
  await new Promise<void>(resolve => probe.close(() => resolve()));
  const manager = new RoomRelayManager({
    bindHost: "127.0.0.1", portStart: port, portEnd: port, hostIdleMs: 10000, clientIdleMs: 5000,
  }, () => {});
  try {
    await Promise.all([host, ...clients].map(bindSocket));
    assert.ok(await manager.allocateRoom("room", "secret", "127.0.0.1"));
    await sendBuffer(host, buildHostRegister("secret"), port, "127.0.0.1");
    for (let i = 0; i < 100 && !manager.getRoomStatus("room").hasActiveHost; i++) await sleep(10);
    const ids: number[] = [];
    for (const index of [0, 1, 0]) {
      const payload = Buffer.from([0, 255, index, ids.length]);
      const packet = once(host, "message", { signal: AbortSignal.timeout(2000) });
      await sendBuffer(clients[index]!, payload, port, "127.0.0.1");
      const [wire] = await packet;
      assert.deepEqual(wire.subarray(0, 7), Buffer.from("STS2R1\x03"));
      assert.deepEqual(wire.subarray(11), payload);
      ids.push(wire.readUInt32BE(7));
      wire[6] = 2;
      const reply = once(clients[index]!, "message", { signal: AbortSignal.timeout(2000) });
      await sendBuffer(host, wire, port, "127.0.0.1");
      assert.deepEqual((await reply)[0], payload);
    }
    assert.equal(ids[0], ids[2]);
    assert.notEqual(ids[0], ids[1]);
    manager["sessions"].get("room")!.cleanup(Date.now() + 6000);
    assert.equal(manager.getRoomStatus("room").clientCount, 0);
  } finally {
    manager.close();
    for (const socket of [host, ...clients]) socket.close();
  }
});
