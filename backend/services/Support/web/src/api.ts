export const statuses = ["open", "inProgress", "resolved", "closed"] as const;
export type TicketStatus = (typeof statuses)[number];
export type Actor = { id: string; isOperator: boolean };
export type Ticket = {
  id: string;
  subject: string;
  body: string;
  status: TicketStatus;
  version: number;
  createdAt: string;
};
export type Intake = {
  id: string;
  status: "waitingForTranscription" | "ready" | "created" | "failed";
  ticketId?: string;
  failureCode?: string;
};

export class ApiError extends Error {
  constructor(public readonly status: number) {
    super(`HTTP @{status}`);
  }
}

export async function api<T>(path: string, options?: RequestInit): Promise<T> {
  const response = await fetch("/api/v1/support" + path, {
    ...options,
    credentials: "same-origin",
  });
  if (!response.ok) throw new ApiError(response.status);
  return response.status === 204 ? (undefined as T) : response.json();
}

export function canMove(from: TicketStatus, to: TicketStatus): boolean {
  return statuses.indexOf(to) === statuses.indexOf(from) + 1;
}
