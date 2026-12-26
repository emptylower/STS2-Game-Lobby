import { RoomRelayManager } from "./relay.js";
import type { Command, Reply } from "./relay-process.js";

let manager: RoomRelayManager;
const rooms = new Set<string>();
const binding = new Set<string>();

function reply(message: Reply) {
  if (process.connected) process.send?.(message);
}

process.on("disconnect", () => {
  manager?.close();
  process.exit(0);
});

process.on("message", async (command: Command) => {
  if (command.type === "init") {
    manager = new RoomRelayManager(command.config, event => {
      reply({ type: "event", event, status: manager.getRoomStatus(event.roomId) });
    });
    manager.start();
    setInterval(() => {
      reply({ type: "snapshot", traffic: manager.getTrafficSnapshot(),
        rooms: Array.from(rooms, id => [id, manager.getRoomStatus(id)]) });
    }, 1000).unref();
  } else if (command.type === "remove") {
    rooms.delete(command.roomId);
    binding.delete(command.roomId);
    manager.removeRoom(command.roomId);
  } else {
    const { roomId, token, host, port } = command.request;
    binding.add(roomId);
    const endpoint = await manager.allocateRoom(roomId, token, host, port);
    if (!binding.delete(roomId) || !endpoint) {
      manager.removeRoom(roomId);
    } else {
      rooms.add(roomId);
    }
    reply({ type: "allocated", roomId, endpoint });
  }
});
