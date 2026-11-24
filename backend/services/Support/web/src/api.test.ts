import { expect, test } from "vitest";
import { canMove } from "./api";

test("the board preserves one-way ticket status rules", () => {
  expect(canMove("open", "inProgress")).toBe(true);
  expect(canMove("inProgress", "resolved")).toBe(true);
  expect(canMove("resolved", "closed")).toBe(true);
  expect(canMove("inProgress", "open")).toBe(false);
  expect(canMove("open", "resolved")).toBe(false);
  expect(canMove("closed", "closed")).toBe(false);
});
