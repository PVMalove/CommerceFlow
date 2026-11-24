import { expect, test } from "@playwright/test";
import type { Ticket } from "../src/api";

test("operator moves a ticket and the requested version is preserved", async ({
  page,
}) => {
  let ticket: Ticket = {
    id: "c5a8ca17-61a4-42d6-9ba6-6786faf5175a",
    subject: "Доставка заказа",
    body: "Уточнить дату доставки.",
    status: "open",
    version: 1,
    createdAt: "2026-01-15T09:00:00Z",
  };
  await page.routeWebSocket("**/api/v1/support/ws", () => {});
  await page.route("**/api/v1/support/**", async (route) => {
    const path = new URL(route.request().url()).pathname;
    if (path.endsWith("/session"))
      return route.fulfill({ json: { id: "operator", isOperator: true } });
    if (path.endsWith("/board")) return route.fulfill({ json: [ticket] });
    if (path.endsWith("/status")) {
      expect(route.request().postDataJSON()).toEqual({
        status: "inProgress",
        expectedVersion: 1,
      });
      ticket = { ...ticket, status: "inProgress", version: 2 };
      return route.fulfill({ json: ticket });
    }
    return route.fulfill({ status: 404 });
  });

  await page.goto("/");
  const handle = page
    .getByRole("region", { name: "Новые" })
    .getByText(ticket.subject);
  const destination = page.getByRole("region", { name: "В работе" });
  await expect(handle).toBeVisible();
  const from = await handle.boundingBox();
  const to = await destination.boundingBox();
  if (!from || !to) throw new Error("Ticket or destination is missing");

  await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2);
  await page.mouse.down();
  await page.mouse.move(to.x + to.width / 2, to.y + 76, { steps: 12 });
  await page.mouse.up();
  await expect(
    page.getByRole("region", { name: "В работе" }).getByText(ticket.subject),
  ).toBeVisible();
  await page
    .getByRole("combobox", { name: "Русский / Հայերեն" })
    .selectOption("hy");
  await expect(
    page.getByRole("region", { name: "Ընթացքում" }).getByText(ticket.subject),
  ).toBeVisible();
  await page.setViewportSize({ width: 390, height: 844 });
  await expect(
    page.getByRole("heading", { name: "Աջակցություն" }),
  ).toBeVisible();
  await expect(page.getByRole("region", { name: "Ընթացքում" })).toBeVisible();
});

test("a customer sees the result of an asynchronous request", async ({
  page,
}) => {
  const intake = { id: "intake-1", status: "created" };
  await page.route("**/api/v1/support/**", async (route) => {
    const path = new URL(route.request().url()).pathname;
    if (path.endsWith("/session"))
      return route.fulfill({ json: { id: "customer", isOperator: false } });
    if (path.endsWith("/intakes/text")) {
      const request = route.request();
      expect(request.headers()["idempotency-key"]).toMatch(/^[0-9a-f-]{36}$/);
      expect(request.postDataJSON()).toEqual({
        subject: "Самовывоз",
        body: "Где найти адрес?",
      });
      return route.fulfill({
        status: 202,
        json: { ...intake, status: "ready" },
      });
    }
    if (path.endsWith("/intakes/intake-1"))
      return route.fulfill({ json: intake });
    return route.fulfill({ json: [] });
  });
  await page.goto("/new");
  await page.getByRole("textbox", { name: "Тема" }).fill("Самовывоз");
  await page
    .getByRole("textbox", { name: "Сообщение" })
    .fill("Где найти адрес?");
  await page.getByRole("button", { name: "Отправить" }).click();
  await expect(
    page.getByRole("alert").getByText("Обращение создано"),
  ).toBeVisible();
});

test("an operator can moderate a message in a closed historical ticket", async ({
  page,
}) => {
  const ticketId = "c5a8ca17-61a4-42d6-9ba6-6786faf5175a";
  const messageId = "6c5ccf14-87ab-4e67-abff-bcad667d3952";
  const ticket = {
    id: ticketId,
    subject: "История доставки",
    status: "CLOSED",
    created_at: "2025-01-15T09:00:00Z",
  };
  const meta = { next_cursor: null, prev_cursor: null };
  let deleted = false;
  await page.route("**/api/v1/support/**", async (route) => {
    const url = new URL(route.request().url());
    if (url.pathname.endsWith("/session"))
      return route.fulfill({ json: { id: "operator", isOperator: true } });
    if (url.pathname.endsWith("/tickets/admin"))
      return route.fulfill({ json: { data: [ticket], meta } });
    if (url.pathname.endsWith("/tickets/" + ticketId)) {
      const message = {
        id: messageId,
        author_id: "other-user",
        created_at: ticket.created_at,
        body: deleted ? "[Сообщение удалено]" : "Текст до модерации",
        is_deleted: deleted,
        is_system: false,
      };
      return route.fulfill({
        json: { data: { ...ticket, messages: [message] }, meta },
      });
    }
    if (
      url.pathname.endsWith("/messages/" + messageId) &&
      route.request().method() === "DELETE"
    ) {
      deleted = true;
      return route.fulfill({ json: { data: null, meta: null } });
    }
    return route.fulfill({ status: 404 });
  });

  await page.goto("/history");
  await page.getByRole("button", { name: "Переписка" }).click();
  const dialog = page.getByRole("dialog", { name: ticket.subject });
  await expect(dialog.getByText("Текст до модерации")).toBeVisible();
  await expect(dialog.getByRole("textbox")).toHaveCount(0);
  page.once("dialog", (message) => message.accept());
  await dialog.getByRole("button", { name: "Удалить сообщение" }).click();
  await expect(dialog.getByText("[Сообщение удалено]")).toBeVisible();
  await expect(
    dialog.getByRole("button", { name: "Удалить сообщение" }),
  ).toHaveCount(0);
});
