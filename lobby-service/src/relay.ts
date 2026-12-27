import dgram, { type RemoteInfo } from "node:dgram";
import { RollingBandwidthMeter, windowMbps } from "./rolling-bandwidth.js";

const MAGIC = Buffer.from("STS2R1", "ascii");
const MESSAGE_TYPE_HOST_REGISTER = 1;
const MESSAGE_TYPE_HOST_DATA = 2;
const MESSAGE_TYPE_CLIENT_DATA = 3;

export interface RelayEndpoint {
  host: string;
  port: number;
}

export interface RelayManagerConfig {
  bindHost: string;
  portStart: number;
  portEnd: number;
  hostIdleMs: number;
  clientIdleMs: number;
}

export interface RelayLogEvent {
  phase: string;
  roomId: string;
  detail: string;
}

export interface RelayTrafficSnapshot {
  inboundMbps: number;
  outboundMbps: number;
  currentBandwidthMbps: number;
  totalBytesInWindow: number;
  windowMs: number;
  activeRooms: number;
  activeHosts: number;
  activeClients: number;
}

interface ClientBinding {
  endpoint: RemoteInfo;
  clientId: number;
  readonly header: Buffer;
  lastSeenAt: number;
}

interface ParsedHostMessage {
  type: "host_register" | "host_data";
  token?: string;
  clientId?: number;
  payload?: Buffer;
}

class RoomRelaySession {
  private readonly clientsByAddress = new Map<string, Map<number, ClientBinding>>();
  private readonly clientsById = new Map<number, ClientBinding>();
  private readonly socket: dgram.Socket;
  private advertisedHost = "";
  private hostEndpoint: RemoteInfo | undefined;
  private hostLastSeenAt = 0;
  private nextClientId = 1;

  constructor(
    readonly roomId: string,
    readonly hostToken: string,
    readonly port: number,
    private readonly bindHost: string,
    private readonly config: RelayManagerConfig,
    private readonly logEvent: (event: RelayLogEvent) => void,
    private readonly inbound: RollingBandwidthMeter,
    private readonly outbound: RollingBandwidthMeter,
  ) {
    this.socket = dgram.createSocket("udp4");
    this.socket.on("message", (message, remote) => {
      this.handleMessage(message, remote);
    });
    this.socket.on("error", (error) => {
      this.logEvent({
        phase: "relay_socket_error",
        roomId: this.roomId,
        detail: `${error.name}: ${error.message}`,
      });
    });
  }

  async bind() {
    await new Promise<void>((resolve, reject) => {
      this.socket.once("error", reject);
      this.socket.bind(this.port, this.bindHost, () => {
        this.socket.off("error", reject);
        resolve();
      });
    });
    this.logEvent({
      phase: "relay_listening",
      roomId: this.roomId,
      detail: `udp://${this.bindHost}:${this.port}`,
    });
  }

  setAdvertisedHost(host: string) {
    this.advertisedHost = host.trim();
  }

  getEndpoint() {
    if (!this.advertisedHost) {
      return null;
    }

    return {
      host: this.advertisedHost,
      port: this.port,
    };
  }

  hasActiveHost() {
    return this.hostEndpoint != null;
  }

  getActiveHostDetail() {
    if (!this.hostEndpoint) {
      return null;
    }

    return `${this.hostEndpoint.address}:${this.hostEndpoint.port}`;
  }

  getClientCount() {
    return this.clientsById.size;
  }

  cleanup(now = Date.now()) {
    if (this.hostEndpoint && now - this.hostLastSeenAt > this.config.hostIdleMs) {
      this.logEvent({
        phase: "relay_host_idle",
        roomId: this.roomId,
        detail: `${this.hostEndpoint.address}:${this.hostEndpoint.port}`,
      });
      this.hostEndpoint = undefined;
      this.hostLastSeenAt = 0;
    }

    for (const client of this.clientsById.values()) {
      if (now - client.lastSeenAt <= this.config.clientIdleMs) {
        continue;
      }

      const { address, port } = client.endpoint;
      const ports = this.clientsByAddress.get(address)!;
      ports.delete(port);
      if (!ports.size) this.clientsByAddress.delete(address);
      this.clientsById.delete(client.clientId);
      this.logEvent({
        phase: "relay_client_idle",
        roomId: this.roomId,
        detail: `clientId=${client.clientId} endpoint=${address}:${port}`,
      });
    }
  }

  close() {
    this.socket.close();
    this.clientsByAddress.clear();
    this.clientsById.clear();
    this.hostEndpoint = undefined;
    this.hostLastSeenAt = 0;
  }

  private handleMessage(message: Buffer, remote: RemoteInfo) {
    this.inbound.recordBytes(message.byteLength);
    const parsed = parseHostMessage(message);
    if (parsed) {
      this.handleHostMessage(parsed, remote);
      return;
    }

    this.handleClientPayload(message, remote);
  }

  private handleHostMessage(message: ParsedHostMessage, remote: RemoteInfo) {
    if (message.type === "host_register") {
      if (!message.token || message.token !== this.hostToken) {
        this.logEvent({
          phase: "relay_host_register_rejected",
          roomId: this.roomId,
          detail: `${remote.address}:${remote.port}`,
        });
        return;
      }

      const endpointChanged = !sameEndpoint(this.hostEndpoint, remote);
      this.hostEndpoint = remote;
      this.hostLastSeenAt = Date.now();
      if (endpointChanged) {
        this.logEvent({
          phase: "relay_host_registered",
          roomId: this.roomId,
          detail: `${remote.address}:${remote.port}`,
        });
      }
      return;
    }

    if (!this.hostEndpoint || !sameEndpoint(this.hostEndpoint, remote)) {
      this.logEvent({
        phase: "relay_host_data_rejected",
        roomId: this.roomId,
        detail: `${remote.address}:${remote.port}`,
      });
      return;
    }

    this.hostLastSeenAt = Date.now();
    if (!message.payload || message.clientId == null) {
      return;
    }

    const client = this.clientsById.get(message.clientId);
    if (!client) {
      return;
    }

    client.lastSeenAt = Date.now();
    this.outbound.recordBytes(message.payload.byteLength);
    this.socket.send(message.payload, client.endpoint.port, client.endpoint.address);
  }

  private handleClientPayload(message: Buffer, remote: RemoteInfo) {
    if (!this.hostEndpoint) {
      return;
    }

    let ports = this.clientsByAddress.get(remote.address);
    if (!ports) {
      ports = new Map();
      this.clientsByAddress.set(remote.address, ports);
    }
    let client = ports.get(remote.port);
    if (!client) {
      const clientId = this.nextClientId++;
      client = {
        endpoint: remote,
        clientId,
        header: encodeClientHeader(clientId),
        lastSeenAt: Date.now(),
      };
      ports.set(remote.port, client);
      this.clientsById.set(client.clientId, client);
      this.logEvent({
        phase: "relay_client_connected",
        roomId: this.roomId,
        detail: `clientId=${client.clientId} endpoint=${remote.address}:${remote.port}`,
      });
    } else {
      client.lastSeenAt = Date.now();
    }

    // One datagram. Neither buffer is mutated while asynchronous sends are pending.
    this.outbound.recordBytes(client.header.byteLength + message.byteLength);
    this.socket.send([client.header, message], this.hostEndpoint.port, this.hostEndpoint.address);
  }
}

export class RoomRelayManager {
  private readonly sessions = new Map<string, RoomRelaySession>();
  private readonly portsInUse = new Set<number>();
  private cleanupTimer: NodeJS.Timeout | null = null;
  private readonly inbound = new RollingBandwidthMeter();
  private readonly outbound = new RollingBandwidthMeter();

  constructor(
    private readonly config: RelayManagerConfig,
    private readonly logEvent: (event: RelayLogEvent) => void,
  ) {}

  start() {
    this.closed = false;
    if (this.cleanupTimer) {
      return;
    }

    this.cleanupTimer = setInterval(() => {
      for (const session of this.sessions.values()) {
        session.cleanup();
      }
    }, 5000);
    this.cleanupTimer.unref();
  }

  private closed = false;

  async allocateRoom(roomId: string, hostToken: string, advertisedHost: string, preferredPort?: number) {
    if (this.closed) return null;
    const existing = this.sessions.get(roomId);
    if (existing) {
      existing.setAdvertisedHost(advertisedHost);
      return existing.getEndpoint();
    }

    // Try each candidate at most once. The OS may already own a port that
    // is free in our in-memory set. Recovery must keep the original port.
    const end = preferredPort ?? this.config.portEnd;
    for (let port = preferredPort ?? this.config.portStart; port <= end; port++) {
      if (this.closed) return null;
      if (port < this.config.portStart || port > this.config.portEnd || this.portsInUse.has(port)) continue;
      this.portsInUse.add(port);
      const session = new RoomRelaySession(
        roomId, hostToken, port, this.config.bindHost, this.config, this.logEvent,
        this.inbound, this.outbound,
      );
      try {
        await session.bind();
      } catch (error) {
        this.portsInUse.delete(port);
        session.close();
        if ((error as NodeJS.ErrnoException).code === "EADDRINUSE") continue;
        break;
      }
      if (this.closed || this.sessions.has(roomId)) {
        session.close();
        this.portsInUse.delete(port);
        return this.sessions.get(roomId)?.getEndpoint() ?? null;
      }
      session.setAdvertisedHost(advertisedHost);
      this.sessions.set(roomId, session);
      this.logEvent({
        phase: "relay_allocated",
        roomId,
        detail: `udp://${advertisedHost}:${port}`,
      });
      return session.getEndpoint();
    }
    this.logEvent({
      phase: "relay_allocation_failed", roomId,
      detail: "no usable UDP port in configured range",
    });
    return null;
  }

  getRoomEndpoint(roomId: string, advertisedHost: string) {
    const session = this.sessions.get(roomId);
    if (!session) {
      return null;
    }

    session.setAdvertisedHost(advertisedHost);
    return session.getEndpoint();
  }

  getRoomStatus(roomId: string) {
    const session = this.sessions.get(roomId);
    if (!session) {
      return {
        hasSession: false,
        hasActiveHost: false,
        activeHostDetail: null,
        clientCount: 0,
      };
    }

    return {
      hasSession: true,
      hasActiveHost: session.hasActiveHost(),
      activeHostDetail: session.getActiveHostDetail(),
      clientCount: session.getClientCount(),
    };
  }

  removeRoom(roomId: string) {
    const session = this.sessions.get(roomId);
    if (!session) {
      return;
    }

    session.close();
    this.sessions.delete(roomId);
    this.portsInUse.delete(session.port);
    this.logEvent({
      phase: "relay_removed",
      roomId,
      detail: `released udp port ${session.port}`,
    });
  }

  close() {
    this.closed = true;
    if (this.cleanupTimer) {
      clearInterval(this.cleanupTimer);
      this.cleanupTimer = null;
    }
    for (const session of this.sessions.values()) {
      session.close();
    }

    this.sessions.clear();
    this.portsInUse.clear();
  }

  getCurrentBandwidthMbps(now = Date.now()) {
    return this.bandwidthSnapshot(now).currentBandwidthMbps;
  }

  private bandwidthSnapshot(now: number) {
    const input = this.inbound.getSnapshot(now);
    const output = this.outbound.getSnapshot(now);
    const totalBytesInWindow = input.totalBytesInWindow + output.totalBytesInWindow;
    return {
      inboundMbps: input.currentBandwidthMbps, outboundMbps: output.currentBandwidthMbps,
      currentBandwidthMbps: windowMbps(totalBytesInWindow, input.windowMs),
      totalBytesInWindow, windowMs: input.windowMs,
    };
  }

  getTrafficSnapshot(now = Date.now()): RelayTrafficSnapshot {
    const bandwidthSnapshot = this.bandwidthSnapshot(now);
    let activeHosts = 0;
    let activeClients = 0;

    for (const session of this.sessions.values()) {
      if (session.hasActiveHost()) {
        activeHosts += 1;
      }

      activeClients += session.getClientCount();
    }

    return {
      ...bandwidthSnapshot,
      activeRooms: this.sessions.size,
      activeHosts,
      activeClients,
    };
  }
}

function sameEndpoint(left: RemoteInfo | undefined, right: RemoteInfo) {
  if (!left) {
    return false;
  }

  return left.address === right.address && left.port === right.port;
}

function parseHostMessage(buffer: Buffer): ParsedHostMessage | null {
  if (buffer.length < MAGIC.length + 1 || buffer.compare(MAGIC, 0, MAGIC.length, 0, MAGIC.length) !== 0) {
    return null;
  }

  const type = buffer.readUInt8(MAGIC.length);
  if (type === MESSAGE_TYPE_HOST_REGISTER) {
    if (buffer.length < MAGIC.length + 3) {
      return null;
    }

    const tokenLength = buffer.readUInt16BE(MAGIC.length + 1);
    const tokenStart = MAGIC.length + 3;
    const tokenEnd = tokenStart + tokenLength;
    if (buffer.length < tokenEnd) {
      return null;
    }

    return {
      type: "host_register",
      token: buffer.subarray(tokenStart, tokenEnd).toString("utf8"),
    };
  }

  if (type === MESSAGE_TYPE_HOST_DATA) {
    if (buffer.length < MAGIC.length + 5) {
      return null;
    }

    return {
      type: "host_data",
      clientId: buffer.readUInt32BE(MAGIC.length + 1),
      payload: buffer.subarray(MAGIC.length + 5),
    };
  }

  return null;
}

function encodeClientHeader(clientId: number) {
  const header = Buffer.allocUnsafe(MAGIC.length + 5);
  MAGIC.copy(header, 0);
  header.writeUInt8(MESSAGE_TYPE_CLIENT_DATA, MAGIC.length);
  header.writeUInt32BE(clientId >>> 0, MAGIC.length + 1);
  return header;
}
