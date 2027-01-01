// The game connection: one JSON frame per WebSocket message, {Op, Id, Body}, the same frames the desktop client sends over TCP.

export class Wire {
  /** @param {{onEvent: (e: object) => void, onClose: () => void}} handlers */
  constructor(handlers) {
    this.handlers = handlers;
    this.waiting = new Map();
    this.nextId = 1;
    this.socket = null;
  }

  open() {
    const url = new URL('/ws', location.href);
    url.protocol = url.protocol === 'https:' ? 'wss:' : 'ws:';
    const socket = new WebSocket(url);
    this.socket = socket;
    return new Promise((resolve, reject) => {
      socket.onopen = () => resolve();
      socket.onmessage = message => this.receive(JSON.parse(message.data));
      socket.onclose = () => {
        reject(new Error('The server did not answer.'));
        for (const { fail } of this.waiting.values()) fail(new Error('The connection was lost.'));
        this.waiting.clear();
        if (this.socket === socket) { this.socket = null; this.handlers.onClose(); }
      };
    });
  }

  receive(frame) {
    if (frame.Op === 'event') { this.handlers.onEvent(frame.Body); return; }
    if (frame.Op?.startsWith('mp-')) { this.handlers.onMp?.(frame); return; }   // the multiplayer HUD's chat (modules/multiplayer-hud.js)
    const waiting = this.waiting.get(frame.Id);
    if (!waiting) return;
    this.waiting.delete(frame.Id);
    waiting.done(frame.Body);
  }

  /** For what the server does not answer; the result comes back as events. */
  send(op, body) {
    if (this.socket?.readyState === WebSocket.OPEN) this.socket.send(JSON.stringify({ Op: op, Id: 0, Body: body }));
  }

  request(op, body) {
    if (this.socket?.readyState !== WebSocket.OPEN) return Promise.reject(new Error('Not connected.'));
    const id = this.nextId++;
    this.socket.send(JSON.stringify({ Op: op, Id: id, Body: body }));
    return new Promise((done, fail) => this.waiting.set(id, { done, fail }));
  }

  /** Close on purpose: no onClose call. */
  close() {
    const socket = this.socket;
    this.socket = null;
    socket?.close();
  }
}
