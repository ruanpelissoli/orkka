import { beforeEach, expect, it } from "vitest";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import "../mocks/intl";
import "../mocks/i18n-navigation";
import { mockApi } from "../mocks/api";
import type { TaskGroup, TaskGroupMember } from "@/lib/types";
import { TaskGroupPanel } from "@/components/task/TaskGroupPanel";

const identifier = "CustomerInvoiceReconciliationTransactionProviderAdapter";
const member: TaskGroupMember = {
  id: "db", number: 42, code: "SHOP-42", title: "Add dbo.usp_" + identifier,
  baseBranch: "master", repoId: "sql", repoName: "accounting-database-tables-stored-procedures-and-migrations",
  repoColor: "#88ccff", currentLane: "PendingQuestions", status: "Active",
  prUrl: null, isMerged: false, prClosed: false, mergeFailureReason: null,
};

const group: TaskGroup = {
  id: "g", title: "Add invoice reconciliation", request: null, status: "AwaitingMerge",
  contract: "GET /api/" + identifier, contractSource: "Declared", mergePolicy: "Gated",
  ready: false, blockedBy: identifier, milestoneId: null, settledAt: null, createdAt: "",
  members: [
    member,
    { ...member, id: "api", number: 43, code: "SHOP-43", repoName: "api", baseBranch: "main", isMerged: true },
    { ...member, id: "web", number: 44, code: "SHOP-44", repoName: "web", baseBranch: "staging", prClosed: true },
  ],
  repoRequests: [{ repoName: identifier, reason: "Update the workflow", status: "Pending", requestedAt: "" }],
};

beforeEach(() => {
  mockApi.taskGroups.get.mockResolvedValue(group);
});

it("keeps the code, state, full title and repository in one link per member and marks the open task", async () => {
  render(<TaskGroupPanel groupId="g" projectId="shop" currentTaskId="db" canEdit={false} />);
  const links = await screen.findAllByRole("link");
  expect(links).toHaveLength(3);
  expect(links[0]).toHaveAttribute("href", "/p/shop/tasks/42");
  expect(links[0]).toHaveAttribute("aria-current", "page");
  expect(links[1]).not.toHaveAttribute("aria-current");
  for (const text of [member.code, member.title, member.repoName!, "lanes.PendingQuestions"]) {
    expect(within(links[0]).getByText(text)).toBeVisible();
  }
  for (const [index, branch] of ["master", "main", "staging"].entries()) {
    expect(within(links[index]).getByText(branch, { selector: "code" })).toBeVisible();
  }
  expect(links[1]).toHaveTextContent("merged");
  expect(links[2]).toHaveTextContent("stuck");
  expect(screen.getByText("status.AwaitingMerge")).toBeVisible();
  expect(screen.queryByRole("button")).toBeNull();
});

it("keeps contract editing and repository decisions outside the navigation links", async () => {
  render(<TaskGroupPanel groupId="g" projectId="shop" canEdit />);
  fireEvent.click(await screen.findByRole("button", { name: "editContract" }));
  const editor = screen.getByRole("textbox", { name: "contract" });
  expect(editor).toHaveValue(group.contract);
  const next = "POST /api/" + identifier;
  fireEvent.change(editor, { target: { value: next } });
  mockApi.taskGroups.get.mockResolvedValue({ ...group, contract: next });
  fireEvent.click(screen.getByRole("button", { name: "saveContract" }));
  expect(await screen.findByText(next, { selector: "pre" })).toBeVisible();
  expect(mockApi.taskGroups.updateContract).toHaveBeenCalledWith("shop", "g", next, "");
  mockApi.taskGroups.get.mockResolvedValue({ ...group, contract: next, repoRequests: [] });
  fireEvent.click(screen.getByRole("button", { name: "approveRepo" }));
  await waitFor(() => expect(screen.queryByText("approveRepo")).toBeNull());
  expect(mockApi.taskGroups.resolveRepoRequest).toHaveBeenCalledWith("shop", "g", identifier, true, "");
});
