import { fork, type ChildProcess } from "node:child_process";
import type { RelayEndpoint, RelayLogEvent, RelayManagerConfig, RelayTrafficSnapshot, RoomRelayManager } from "./relay.js";

type Status = ReturnType<RoomRelayManager["getRoomStatus"]>;
type Allocation = { roomId: string; token: string; host: string; port?: number };
export type Command =
  | { type: "init"; config: RelayManagerConfig }
  | { type: "allocate"; request: Allocation }
  | { type: "remove"; roomId: string };
export type Reply =
  | { type: "allocated"; roomId: string; endpoint: RelayEndpoint | null }
  | { type: "event"; event: RelayLogEvent; status: Status }
  | { type: "snapshot"; traffic: RelayTrafficSnapshot; rooms: [string, Status][] };

const emptyStatus = { hasSession: false, hasActiveHost: false, activeHostDetail: null, clientCount: 0 };
const emptyTraffic = { inboundMbps: 0, outboundMbps: 0, currentBandwidthMbps: 0, totalBytesInWindow: 0, windowMs: 30000, activeRooms: 0, activeHosts: 0, activeClients: 0 };

// IPC carries room lifecycle messages and aggregate stats only. UDP stays in the child.
export class RelayProcess {
  private child?: ChildProcess | undefined;
  private restart?: NodeJS.Timeout;
  private closed = false;
  private traffic: RelayTrafficSnapshot = emptyTraffic;
  private readonly rooms = new Map<string, Allocation>();
  private readonly states = new Map<string, Status>();
  private readonly pending = new Map<string, (endpoint: RelayEndpoint | null) => void>();

  constructor(private readonly config: RelayManagerConfig, private readonly log: (event: RelayLogEvent) => void) {}

  start() {
    if (this.child) return;
    this.closed = false;
    const child = fork(new URL("./relay-child.js", import.meta.url), [], {
      execArgv: [], env: { SystemRoot: process.env.SystemRoot, PATH: process.env.PATH },
    });
    this.child = child;
    child.on("message", (reply: Reply) => {
      if (child !== this.child || this.closed) return;
      if (reply.type === "snapshot") {
        this.traffic = reply.traffic;
        for (const [id, state] of reply.rooms) if (this.rooms.has(id)) this.states.set(id, state);
      } else if (reply.type === "event") {
        if (!this.rooms.has(reply.event.roomId)) return;
        this.states.set(reply.event.roomId, reply.status);
        this.log(reply.event);
      } else {
        this.pending.get(reply.roomId)?.(reply.endpoint);
      }
    });
    child.on("error", error => {
      console.error("[relay] child error", error.message);
      child.kill();
    });
    child.once("close", () => {
      this.child = undefined;
      this.traffic = emptyTraffic;
      this.states.clear();
      for (const finish of [...this.pending.values()]) finish(null);
      if (this.closed) return;
      for (const roomId of this.rooms.keys()) {
        this.log({ phase: "relay_removed", roomId, detail: "relay child exited" });
      }
      console.error("[relay] child exited, restarting in 2 seconds");
      this.restart = setTimeout(() => this.start(), 2000);
    });
    this.send({ type: "init", config: this.config });
    for (const request of this.rooms.values()) void this.bind(request);
  }

  private send(command: Command) {
    const child = this.child;
    if (child?.connected) child.send(command, error => { if (error) child.kill(); });
  }

  private bind(request: Allocation): Promise<RelayEndpoint | null> {
    const id = request.roomId;
    return new Promise(resolve => {
      const timer = setTimeout(() => {
        this.send({ type: "remove", roomId: id });
        this.pending.get(id)?.(null);
      }, 5000);
      this.pending.set(id, endpoint => {
        clearTimeout(timer);
        this.pending.delete(id);
        if (endpoint) request.port = endpoint.port;
        else if (!request.port) this.rooms.delete(id);
        if (!endpoint) this.states.delete(id);
        resolve(endpoint);
      });
      this.send({ type: "allocate", request });
    });
  }

  async allocateRoom(roomId: string, token: string, host: string) {
    if (this.closed || !this.child?.connected || this.pending.has(roomId)) return null;
    if (this.rooms.has(roomId)) return this.getRoomEndpoint(roomId, host);
    const request = { roomId, token, host };
    this.rooms.set(roomId, request);
    return this.bind(request);
  }

  getRoomEndpoint(roomId: string, host: string) {
    const port = this.rooms.get(roomId)?.port;
    return port && host && this.getRoomStatus(roomId).hasSession ? { host, port } : null;
  }

  getRoomStatus(roomId: string): Status { return this.states.get(roomId) ?? emptyStatus; }
  getTrafficSnapshot() { return this.traffic; }

  removeRoom(roomId: string) {
    this.pending.get(roomId)?.(null);
    this.rooms.delete(roomId);
    this.states.delete(roomId);
    this.send({ type: "remove", roomId });
  }

  async close() {
    this.closed = true;
    clearTimeout(this.restart);
    this.rooms.clear();
    const child = this.child;
    if (child) await new Promise<void>(resolve => {
      child.once("close", () => resolve());
      child.kill();
    });
  }
}
