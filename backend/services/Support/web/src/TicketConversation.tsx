import { useState, type FormEvent } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import {
  Alert,
  Button,
  Dialog,
  DialogContent,
  DialogTitle,
  TextField,
} from "@mui/material";
import { api, type Actor } from "./api";
import type { Copy } from "./locale";

type PageMeta = { next_cursor: string | null; prev_cursor: string | null };
type Page<T> = { data: T; meta: PageMeta };
type TicketSummary = {
  id: string;
  subject: string;
  status: "OPEN" | "IN_PROGRESS" | "RESOLVED" | "CLOSED";
  created_at: string;
};
type Message = {
  id: string;
  author_id: string | null;
  body: string;
  created_at: string;
  is_system: boolean;
  is_deleted: boolean;
};

function query(cursor?: { direction: string; token: string }) {
  const params = new URLSearchParams({ limit: "20" });
  if (cursor) params.set(cursor.direction, cursor.token);
  return "?" + params;
}

export function History({ actor, copy }: { actor: Actor; copy: Copy }) {
  const [cursor, setCursor] = useState<{ direction: string; token: string }>();
  const [current, setCurrent] = useState<string>();
  const collection = actor.isOperator ? "/tickets/admin" : "/tickets";
  const history = useQuery({
    queryKey: ["history", actor.id, cursor, actor.isOperator],
    refetchInterval: 30_000,
    queryFn: () => api<Page<TicketSummary[]>>(collection + query(cursor)),
  });

  return (
    <section>
      {history.isPending && <p>{copy.loading}</p>}
      {history.isError && <Alert severity="error">{copy.error}</Alert>}
      {history.data?.data.length === 0 && <p>{copy.empty}</p>}
      {history.data?.data.map((ticket) => (
        <article key={ticket.id} className="ticket">
          <time dateTime={ticket.created_at}>{date(ticket.created_at)}</time>
          <h3>{ticket.subject}</h3>
          <Button onClick={() => setCurrent(ticket.id)}>{copy.thread}</Button>
        </article>
      ))}
      <Pagination meta={history.data?.meta} setCursor={setCursor} copy={copy} />
      {current && (
        <TicketConversation
          key={current}
          id={current}
          actor={actor}
          copy={copy}
          close={() => setCurrent(undefined)}
        />
      )}
    </section>
  );
}

export function TicketConversation({
  id,
  actor,
  copy,
  close,
}: {
  id: string;
  actor: Actor;
  copy: Copy;
  close: () => void;
}) {
  const client = useQueryClient();
  const [cursor, setCursor] = useState<{ direction: string; token: string }>();
  const [editing, setEditing] = useState<string>();
  const [body, setBody] = useState("");
  const path = "/tickets/" + id;
  const thread = useQuery({
    queryKey: ["conversation", actor.id, id, cursor],
    refetchInterval: 30_000,
    queryFn: () =>
      api<Page<TicketSummary & { messages: Message[] }>>(path + query(cursor)),
  });
  const update = useMutation({
    mutationFn: (operation: {
      method: "POST" | "PATCH" | "DELETE";
      messageId?: string;
      body?: string;
    }) =>
      api<unknown>(
        path +
          "/messages" +
          (operation.messageId ? "/" + operation.messageId : ""),
        {
          method: operation.method,
          headers:
            operation.body === undefined
              ? {}
              : { "Content-Type": "application/json" },
          body:
            operation.body === undefined
              ? undefined
              : JSON.stringify({ body: operation.body }),
        },
      ),
    onSuccess: () => {
      setBody("");
      setEditing(undefined);
      void client.invalidateQueries({
        queryKey: ["conversation", actor.id, id],
      });
      void client.invalidateQueries({ queryKey: ["history", actor.id] });
      void client.invalidateQueries({ queryKey: ["board", actor.id] });
    },
  });

  const closed = thread.data?.data.status === "CLOSED";

  function submit(event: FormEvent) {
    event.preventDefault();
    update.mutate({
      method: editing ? "PATCH" : "POST",
      messageId: editing,
      body,
    });
  }

  return (
    <Dialog open onClose={close} fullWidth maxWidth="sm">
      <DialogTitle>{thread.data?.data.subject ?? copy.thread}</DialogTitle>
      <DialogContent>
        {thread.isPending && <p>{copy.loading}</p>}
        {thread.isError && <Alert severity="error">{copy.error}</Alert>}
        {update.isError && <Alert severity="error">{copy.error}</Alert>}
        {thread.data?.data.messages.map((message) => {
          const editable = !closed && message.author_id === actor.id;
          const mutable = !message.is_system && !message.is_deleted;
          return (
            <article className="thread-message" key={message.id}>
              <time dateTime={message.created_at}>
                {date(message.created_at)}
              </time>
              <p>{message.body}</p>
              {mutable && editable && (
                <Button
                  size="small"
                  disabled={update.isPending}
                  onClick={() => {
                    setEditing(message.id);
                    setBody(message.body);
                  }}
                >
                  {copy.edit}
                </Button>
              )}
              {mutable && (editable || actor.isOperator) && (
                <Button
                  size="small"
                  disabled={update.isPending}
                  onClick={() => {
                    if (window.confirm(copy.confirmDelete))
                      update.mutate({
                        method: "DELETE",
                        messageId: message.id,
                      });
                  }}
                >
                  {copy.deleteMessage}
                </Button>
              )}
            </article>
          );
        })}
        <Pagination
          meta={thread.data?.meta}
          setCursor={setCursor}
          copy={copy}
        />
        {thread.data && !closed && (
          <form className="thread-form" onSubmit={submit}>
            <TextField
              label={copy.message}
              required
              multiline
              minRows={3}
              value={body}
              slotProps={{ htmlInput: { maxLength: 10000 } }}
              onChange={(event) => setBody(event.target.value)}
            />
            <div>
              <Button
                type="submit"
                variant="contained"
                disabled={update.isPending || !body.trim()}
              >
                {editing ? copy.save : copy.submit}
              </Button>
              {editing && (
                <Button
                  onClick={() => {
                    setEditing(undefined);
                    setBody("");
                  }}
                >
                  {copy.cancel}
                </Button>
              )}
            </div>
          </form>
        )}
        <Button onClick={close}>{copy.close}</Button>
      </DialogContent>
    </Dialog>
  );
}

function Pagination({
  meta,
  setCursor,
  copy,
}: {
  meta: PageMeta | undefined;
  setCursor: (cursor: { direction: string; token: string }) => void;
  copy: Copy;
}) {
  if (!meta?.prev_cursor && !meta?.next_cursor) return null;
  return (
    <div className="pagination">
      <Button
        disabled={!meta.prev_cursor}
        onClick={() => {
          if (meta.prev_cursor)
            setCursor({ direction: "before", token: meta.prev_cursor });
        }}
      >
        {copy.previous}
      </Button>
      <Button
        disabled={!meta.next_cursor}
        onClick={() => {
          if (meta.next_cursor)
            setCursor({ direction: "after", token: meta.next_cursor });
        }}
      >
        {copy.next}
      </Button>
    </div>
  );
}

function date(value: string): string {
  return new Intl.DateTimeFormat(document.documentElement.lang, {
    dateStyle: "medium",
    timeStyle: "short",
  }).format(new Date(value));
}
