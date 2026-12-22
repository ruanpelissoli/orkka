import { beforeEach, expect, it, vi } from "vitest";
import { fireEvent, render, screen } from "@testing-library/react";
import "../mocks/intl";
import { mockApi } from "../mocks/api";
import type { Task } from "@/lib/types";
import { TaskBranchChange } from "@/components/task/TaskBranchChange";

const paused = {
  id: "t1", repoId: "api", branchName: "orkka/APP-8-r1",
  currentLane: "PendingQuestions", status: "WaitingAnswer",
} as Task;

beforeEach(() => {
  mockApi.tasks.changeBranch.mockReset().mockResolvedValue(undefined);
});

it("switches the paused task to the exact local name without automatically resuming it", async () => {
  const onChanged = vi.fn();
  const { rerender } = render(<TaskBranchChange task={paused} onChanged={onChanged} />);
  expect(screen.getByText(paused.branchName!)).toBeVisible();
  fireEvent.click(screen.getByRole("button", { name: "change" }));
  const input = screen.getByLabelText("newName");
  for (const value of ["main", "feature/", "hotfix/../main", "feature/x.lock", "feature/x:other"]) {
    fireEvent.change(input, { target: { value } });
    expect(screen.getByRole("button", { name: "apply" })).toBeDisabled();
  }
  const branch = "feature/compliance-4654-aa-typology-table-columns";
  fireEvent.change(input, { target: { value: branch } });
  fireEvent.click(screen.getByRole("button", { name: "apply" }));
  await screen.findByRole("button", { name: "change" });
  expect(mockApi.tasks.changeBranch).toHaveBeenCalledWith("t1", paused.branchName, branch, "");
  expect(onChanged).toHaveBeenCalledWith(branch);
  rerender(<TaskBranchChange task={{ ...paused, branchName: branch }} onChanged={onChanged} />);
  expect(screen.getByText(branch)).toBeVisible();
  expect(screen.getByRole("status")).toHaveTextContent("answer");
});

it("retains the saved branch and draft if the runner rejects the switch", async () => {
  mockApi.tasks.changeBranch.mockRejectedValueOnce(new Error("diverged"));
  const onChanged = vi.fn();
  render(<TaskBranchChange task={{ ...paused, status: "Blocked", currentLane: "Developing" }} onChanged={onChanged} />);
  fireEvent.click(screen.getByRole("button", { name: "change" }));
  fireEvent.change(screen.getByLabelText("newName"), { target: { value: "hotfix/APP-8" } });
  fireEvent.click(screen.getByRole("button", { name: "apply" }));
  expect(await screen.findByText("error")).toBeVisible();
  expect(screen.getByLabelText("newName")).toHaveValue("hotfix/APP-8");
  expect(screen.getByText(paused.branchName!)).toBeVisible();
  expect(onChanged).not.toHaveBeenCalled();
});

it("does not offer a switch for active, published or shared branches", () => {
  for (const props of [
    { status: "Active" }, { prUrl: "orkka-local://pull/3" }, { publishedPrUrl: "https://example.test/3" },
    { branchName: null }, { storyOrder: 0 }, { isMerged: true }, { ownershipLost: true }, { isInteractive: true },
  ] satisfies Partial<Task>[]) {
    const { container, unmount } = render(<TaskBranchChange task={{ ...paused, ...props }} onChanged={vi.fn()} />);
    expect(container).toBeEmptyDOMElement();
    unmount();
  }
});
