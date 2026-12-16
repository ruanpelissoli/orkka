import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import type { InboxItem, ProjectSettings } from "@/lib/types";
import { TicketRules } from "@/components/project/TicketRules";
import { DecisionPanel } from "@/components/inbox/DecisionPanel";

const api = vi.hoisted(() => ({
  tasks: { get: vi.fn() },
  plans: { latest: vi.fn(), review: vi.fn() },
  messages: { list: vi.fn(), send: vi.fn() },
  delivery: { decide: vi.fn() },
}));
vi.mock("@/lib/api", () => ({ api }));
vi.mock("@/hooks/use-client-api", () => {
  const run = (action: (token: string) => Promise<unknown>) => action("session");
  return { useClientApi: () => run };
});
vi.mock("@/i18n/navigation", () => ({ Link: "a" }));
vi.mock("@/components/ui", () => ({ Markdown: "div" }));
vi.mock("@/components/task/EvidencePanel", () => ({ EvidencePanel: () => null }));

const item = { projectId: "p", taskId: "t", number: 1, kind: "plan_approval", title: "Test task" } as InboxItem;
const onDone = vi.fn().mockResolvedValue(undefined);

describe("Ticket automation", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    api.tasks.get.mockResolvedValue({ id: "t", repoId: "repo" });
    api.plans.latest.mockResolvedValue({ id: "plan", content: { summary: "Expected summary", approach: "Approach" } });
  });

  it("adds a ticket rule without losing other project settings", () => {
    const settings = { maxParallelTasks: 2, qaEnabled: true } as ProjectSettings;
    const save = vi.fn();
    render(<TicketRules settings={settings} disabled={false} save={save} />);
    fireEvent.change(screen.getByLabelText("Match value"), { target: { value: " ready " } });
    fireEvent.change(screen.getByLabelText("Automation mode"), { target: { value: "plan" } });
    fireEvent.click(screen.getByText("Add rule"));
    expect(save).toHaveBeenCalledWith({
      ...settings, ticketRules: [{ field: "label", value: "ready", mode: "plan" }],
    });
  });

  it("can approve a plan and advance without leaving the inbox", async () => {
    render(<DecisionPanel item={item} onDone={onDone} />);
    fireEvent.click(await screen.findByText("Approve plan"));
    await waitFor(() => expect(onDone).toHaveBeenCalledOnce());
    expect(api.plans.review).toHaveBeenCalledWith("t", "plan", { decision: "Approved" }, "session");
  });

  it("shows a trial without offering implementation", async () => {
    api.tasks.get.mockResolvedValue({ id: "t", trialPlan: true });
    render(<DecisionPanel item={item} onDone={onDone} />);
    expect(await screen.findByText("Expected summary")).toBeTruthy();
    expect(screen.queryByText("Approve plan")).toBeNull();
    fireEvent.click(screen.getByText("Archive trial"));
    await waitFor(() => expect(api.delivery.decide).toHaveBeenCalledWith("t", "archive", null, "session"));
  });

  it("answers the latest ordinary question", async () => {
    api.messages.list.mockResolvedValue([{ messageType: "question", content: "Choose a format", metadata: {} }]);
    render(<DecisionPanel item={{ ...item, kind: "question" }} onDone={onDone} />);
    fireEvent.change(await screen.findByLabelText("Your answer"), { target: { value: " CSV " } });
    fireEvent.click(screen.getByText("Answer and resume"));
    await waitFor(() => expect(api.messages.send).toHaveBeenCalledWith("t", { content: "CSV", messageType: "answer" }, "session"));
  });

  it("resolves only the requirements that the person saw", async () => {
    api.tasks.get.mockResolvedValue({ description: "Old", pendingSpec: "New" });
    render(<DecisionPanel item={{ ...item, kind: "scope_change" }} onDone={onDone} />);
    fireEvent.click(await screen.findByText("Replan"));
    await waitFor(() => expect(api.delivery.decide).toHaveBeenCalledWith("t", "replan", "New", "session"));
  });
});
