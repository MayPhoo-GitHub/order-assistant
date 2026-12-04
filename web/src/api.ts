export type Role = "user" | "assistant";

export interface ChatTurn {
  role: Role;
  text: string;
}

export interface ToolCall {
  name: string;
  label: string;
  input: Record<string, unknown>;
  isError: boolean;
}

export interface Usage {
  inputTokens: number;
  outputTokens: number;
  cacheReadTokens: number;
  costUsd: number;
  modelCalls: number;
  elapsedMs: number;
}

export interface ChatReply {
  reply: string;
  toolCalls: ToolCall[];
  usage: Usage;
}

/** One tool call as the agent works through a question. */
export interface Step {
  id: string;
  label: string;
  status: "running" | "done" | "error";
}

export type OrderStatus =
  | "Placed"
  | "Accepted"
  | "Preparing"
  | "OutForDelivery"
  | "Delivered"
  | "Cancelled"
  | "RejectedByRestaurant";

export interface OrderSummary {
  orderId: string;
  restaurant: string;
  branch: string;
  channel: string;
  status: OrderStatus;
  placedAt: string;
  total: number;
}

export interface ReconciliationReport {
  scope: string;
  ordersChecked: number;
  ordersWithIssues: number;
  owedToRestaurant: number;
  owedToCustomers: number;
  issues: { orderId: string; kind: string; owedTo: "Restaurant" | "Customer"; amount: number; detail: string }[];
}

export class ApiError extends Error {
  constructor(
    message: string,
    public status: number,
  ) {
    super(message);
  }
}

async function readError(res: Response): Promise<ApiError> {
  const problem = await res.json().catch(() => null);
  return new ApiError(problem?.detail ?? problem?.error ?? `Request failed (${res.status})`, res.status);
}

/**
 * Asks the agent and reports each tool call as it happens (server-sent events over a POST).
 * Resolves with the final answer.
 */
export async function askAssistant(
  messages: ChatTurn[],
  onStep: (step: Step) => void,
  signal?: AbortSignal,
): Promise<ChatReply> {
  const res = await fetch("/api/chat/stream", {
    method: "POST",
    headers: { "Content-Type": "application/json", Accept: "text/event-stream" },
    body: JSON.stringify({ messages }),
    signal,
  });
  if (!res.ok || !res.body) throw await readError(res);

  const reader = res.body.pipeThrough(new TextDecoderStream()).getReader();
  let buffer = "";
  for (;;) {
    const { value, done } = await reader.read();
    if (done) break;
    buffer += value;
    let boundary: number;
    while ((boundary = buffer.indexOf("\n\n")) >= 0) {
      const raw = buffer.slice(0, boundary);
      buffer = buffer.slice(boundary + 2);
      const event = /^event: (.*)$/m.exec(raw)?.[1];
      const data = /^data: (.*)$/m.exec(raw)?.[1];
      if (!event || !data) continue;
      const payload = JSON.parse(data);
      if (event === "step") onStep(payload as Step);
      else if (event === "answer") return payload as ChatReply;
      else if (event === "error") throw new ApiError(payload.message, payload.status);
    }
  }
  throw new ApiError("The connection closed before the answer arrived. Please ask again.", 0);
}

export async function getOrders(): Promise<OrderSummary[]> {
  const res = await fetch("/api/orders");
  if (!res.ok) throw await readError(res);
  return res.json();
}

export async function getReconciliation(date: string): Promise<ReconciliationReport> {
  const res = await fetch(`/api/reconciliation?date=${encodeURIComponent(date)}`);
  if (!res.ok) throw await readError(res);
  return res.json();
}
