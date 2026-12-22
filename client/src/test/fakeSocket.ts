/** A WebSocket under the test's control. `FakeSocket.all` lists every one opened, oldest first. */
export class FakeSocket {
  static OPEN = 1;
  static all: FakeSocket[] = [];
  static last = () => FakeSocket.all.at(-1)!;
  readyState = 0;
  closed = false;
  sent: string[] = [];
  onopen?: () => void;
  onclose?: () => void;
  onmessage?: (e: { data: unknown }) => void;
  url: string;
  constructor(url: string) { this.url = url; FakeSocket.all.push(this); }
  send(text: string) { this.sent.push(text); }
  close() { this.closed = true; }
  open() { this.readyState = 1; this.onopen?.(); }
  drop() { this.readyState = 3; this.onclose?.(); }
  raw(data: unknown) { this.onmessage?.({ data }); }
  message(type: string, payload?: unknown) { this.raw(JSON.stringify({ type, payload })); }
}
