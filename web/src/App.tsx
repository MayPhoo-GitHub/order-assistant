import { FormEvent, useEffect, useRef, useState } from "react";
import {
  ApiError,
  askAssistant,
  ChatTurn,
  getOrders,
  getReconciliation,
  OrderStatus,
  OrderSummary,
  ReconciliationReport,
  Step,
  ToolCall,
  Usage,
} from "./api";

interface Message extends ChatTurn {
  toolCalls?: ToolCall[];
  usage?: Usage;
  isError?: boolean;
}

const EXAMPLES = [
  "Where is order 1042?",
  "Which orders from yesterday don't match their payments?",
  "Did Talabat pay us the right commission?",
  "Why was order 1038 cancelled, and was the customer refunded?",
  "Which orders are out for delivery right now?",
];

const STATUS_LABEL: Record<OrderStatus, string> = {
  Placed: "Placed",
  Accepted: "Accepted",
  Preparing: "Preparing",
  OutForDelivery: "Out for delivery",
  Delivered: "Delivered",
  Cancelled: "Cancelled",
  RejectedByRestaurant: "Rejected",
};

const DUBAI = "Asia/Dubai";
const dubaiDay = (d: Date) => d.toLocaleDateString("en-CA", { timeZone: DUBAI });
const time = (iso: string) =>
  new Date(iso).toLocaleTimeString("en-AE", { hour: "numeric", minute: "2-digit", timeZone: DUBAI });
const isToday = (iso: string) => dubaiDay(new Date(iso)) === dubaiDay(new Date());
const yesterday = () => dubaiDay(new Date(Date.now() - 24 * 60 * 60 * 1000)); // Dubai has no DST
const aed = (n: number) =>
  `AED ${n.toLocaleString("en-AE", { minimumFractionDigits: Number.isInteger(n) ? 0 : 2, maximumFractionDigits: 2 })}`;

function usageLine(u: Usage, tools: number) {
  const tokens = u.inputTokens + u.outputTokens;
  const cost = u.costUsd < 0.01 ? `<$0.01` : `$${u.costUsd.toFixed(2)}`;
  return `${tools} tool call${tools === 1 ? "" : "s"} · ${(u.elapsedMs / 1000).toFixed(1)}s · ${tokens.toLocaleString()} tokens · ${cost}`;
}

export default function App() {
  const [messages, setMessages] = useState<Message[]>([]);
  const [steps, setSteps] = useState<Step[]>([]);
  const [draft, setDraft] = useState("");
  const [busy, setBusy] = useState(false);
  const [orders, setOrders] = useState<OrderSummary[] | null>(null);
  const [recon, setRecon] = useState<ReconciliationReport | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const endRef = useRef<HTMLDivElement>(null);
  const inputRef = useRef<HTMLTextAreaElement>(null);
  const abortRef = useRef<AbortController | null>(null);

  useEffect(() => {
    getOrders().then(setOrders).catch((e: Error) => setLoadError(e.message));
    getReconciliation(yesterday()).then(setRecon).catch(() => undefined);
    return () => abortRef.current?.abort();
  }, []);

  useEffect(() => {
    endRef.current?.scrollIntoView({ behavior: "smooth", block: "end" });
  }, [messages, steps, busy]);

  async function send(text: string) {
    const question = text.trim();
    if (!question || busy) return;
    const history = [...messages.filter((m) => !m.isError), { role: "user" as const, text: question }];
    setMessages((m) => [...m, { role: "user", text: question }]);
    setDraft("");
    setSteps([]);
    setBusy(true);
    abortRef.current = new AbortController();
    try {
      const turns: ChatTurn[] = history.slice(-20).map(({ role, text }) => ({ role, text }));
      const answer = await askAssistant(
        turns,
        (step) =>
          setSteps((all) => {
            const i = all.findIndex((s) => s.id === step.id);
            if (i < 0) return [...all, step];
            const next = [...all];
            next[i] = { ...next[i], status: step.status };
            return next;
          }),
        abortRef.current.signal,
      );
      setMessages((m) => [...m, { role: "assistant", text: answer.reply, toolCalls: answer.toolCalls, usage: answer.usage }]);
    } catch (e) {
      if (e instanceof DOMException && e.name === "AbortError") return;
      const text =
        e instanceof ApiError && e.status === 503
          ? "The assistant isn't connected to Claude yet. Add an Anthropic API key to the API (see the README), then ask again."
          : e instanceof Error
            ? e.message
            : "Something went wrong. Ask again.";
      setMessages((m) => [...m, { role: "assistant", text, isError: true }]);
    } finally {
      setBusy(false);
      setSteps([]);
      inputRef.current?.focus();
    }
  }

  function onSubmit(e: FormEvent) {
    e.preventDefault();
    void send(draft);
  }

  const todays = (orders ?? []).filter((o) => isToday(o.placedAt)).reverse();

  return (
    <div className="shell">
      <header className="masthead">
        <h1>Order Assistant</h1>
        <p>
          Ask about any order, payment, delivery or payout in plain English. An AI agent looks up the live order API and
          the reconciliation engine, and shows every check it made.
        </p>
      </header>

      <main className="layout">
        <section className="chat" aria-label="Conversation">
          <div className="thread" aria-live="polite">
            {messages.length === 0 && (
              <div className="empty">
                <p>Try one of these, or ask your own question:</p>
                <ul className="examples">
                  {EXAMPLES.map((q) => (
                    <li key={q}>
                      <button type="button" onClick={() => send(q)}>
                        {q}
                      </button>
                    </li>
                  ))}
                </ul>
              </div>
            )}

            {messages.map((m, i) =>
              m.role === "user" ? (
                <p key={i} className="question">
                  {m.text}
                </p>
              ) : (
                <article key={i} className={m.isError ? "ticket ticket-error" : "ticket"}>
                  <p className="ticket-body">{withBold(m.text)}</p>
                  {m.toolCalls && m.toolCalls.length > 0 && (
                    <ul className="ticket-source">
                      {m.toolCalls.map((c, j) => (
                        <li key={j} className={c.isError ? "check check-error" : "check"}>
                          {c.label}
                        </li>
                      ))}
                    </ul>
                  )}
                  {m.usage && <p className="ticket-meta">{usageLine(m.usage, m.toolCalls?.length ?? 0)}</p>}
                </article>
              ),
            )}

            {busy && (
              <article className="ticket ticket-pending" aria-label="Working on it">
                <p className="ticket-body">{steps.length === 0 ? "Thinking…" : "Checking…"}</p>
                {steps.length > 0 && (
                  <ul className="ticket-source">
                    {steps.map((s) => (
                      <li key={s.id} className={`check check-${s.status}`}>
                        {s.label}
                      </li>
                    ))}
                  </ul>
                )}
              </article>
            )}
            <div ref={endRef} />
          </div>

          <form className="composer" onSubmit={onSubmit}>
            <label htmlFor="question" className="visually-hidden">
              Your question
            </label>
            <textarea
              id="question"
              ref={inputRef}
              rows={1}
              maxLength={2000}
              value={draft}
              placeholder="Ask about an order, e.g. was order 1039 refunded?"
              onChange={(e) => setDraft(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === "Enter" && !e.shiftKey) {
                  e.preventDefault();
                  void send(draft);
                }
              }}
            />
            <button type="submit" disabled={busy || !draft.trim()}>
              Ask
            </button>
          </form>
        </section>

        <aside className="board" aria-label="Today's orders and reconciliation">
          {recon && (
            <section className="recon">
              <h2>Yesterday's reconciliation</h2>
              {recon.issues.length === 0 ? (
                <p className="board-note">All {recon.ordersChecked} orders match.</p>
              ) : (
                <>
                  <p className="recon-summary">
                    {recon.ordersWithIssues} of {recon.ordersChecked} orders don't match
                  </p>
                  <dl className="recon-totals">
                    <div>
                      <dt>Owed to us</dt>
                      <dd>{aed(recon.owedToRestaurant)}</dd>
                    </div>
                    <div>
                      <dt>Owed to customers</dt>
                      <dd>{aed(recon.owedToCustomers)}</dd>
                    </div>
                  </dl>
                  <button
                    type="button"
                    className="recon-ask"
                    disabled={busy}
                    onClick={() => send("Which orders from yesterday don't match, and what should we do about each?")}
                  >
                    Ask the assistant what to do
                  </button>
                </>
              )}
            </section>
          )}

          <h2>Today's orders</h2>
          {loadError && <p className="board-note">{loadError}. Is the API running?</p>}
          {!orders && !loadError && <p className="board-note">Loading orders…</p>}
          <ol className="rail">
            {todays.map((o) => (
              <li key={o.orderId}>
                <button type="button" onClick={() => send(`Tell me about order ${o.orderId}`)} disabled={busy}>
                  <span className="rail-id">#{o.orderId}</span>
                  <span className="rail-where">
                    {o.restaurant}, {o.branch}
                  </span>
                  <span className={`status status-${o.status}`}>{STATUS_LABEL[o.status]}</span>
                  <span className="rail-meta">
                    {time(o.placedAt)} via {o.channel}, {aed(o.total)}
                  </span>
                </button>
              </li>
            ))}
          </ol>
          <p className="board-note">Sample data for two made-up restaurants. Tap an order to ask about it.</p>
        </aside>
      </main>
    </div>
  );
}

/** Renders Claude's **bold** spans as <strong>; everything else stays plain text (no HTML injection). */
function withBold(text: string) {
  return text.split(/(\*\*[^*\n]+\*\*)/g).map((part, i) =>
    part.startsWith("**") && part.endsWith("**") && part.length > 4 ? (
      <strong key={i}>{part.slice(2, -2)}</strong>
    ) : (
      part
    ),
  );
}
