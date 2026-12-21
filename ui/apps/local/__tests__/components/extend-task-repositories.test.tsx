import { it, expect, vi } from "vitest";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import "../mocks/intl";
import { mockApi } from "../mocks/api";
import type { Task, ProjectRepo, ProjectAgent } from "@/lib/types";
import { ExtendTaskRepositories } from "@/components/task/ExtendTaskRepositories";

const task = { id: "t", repoId: "api", currentLane: "Developing" } as Task;
const repos = ["api", "web", "mobile"].map((id) => ({ id, name: id }) as ProjectRepo);

it("keeps the primary and queues only the selected repositories in order", async () => {
  const refresh = vi.fn();
  mockApi.tasks.extendRepositories.mockResolvedValue(undefined);
  render(<ExtendTaskRepositories task={task} repos={repos} onChanged={refresh} />);
  fireEvent.click(screen.getByText("title"));
  expect(screen.queryByLabelText("api")).toBeNull();
  fireEvent.click(screen.getByLabelText("mobile"));
  fireEvent.click(screen.getByLabelText("web"));
  expect(screen.getByText("api → mobile → web")).toBeInTheDocument();
  fireEvent.click(screen.getByText("queue"));
  await waitFor(() => expect(refresh).toHaveBeenCalledOnce());
  expect(mockApi.tasks.extendRepositories).toHaveBeenCalledWith("t", ["mobile", "web"], "");
});

it("shows the agent for each new repo and honors the model override shared by a split", () => {
  const agents = [
    { id: "dba", name: "Sage", role: "DBA", repoIds: ["db"], model: "claude-opus-5" },
    { id: "ui", name: "Pixel", role: "FrontendDev", repoIds: ["web"], model: "gemini-3-pro" },
    { id: "generalist", name: "Nova", role: "FullStackDev", repoIds: [], model: "gpt-5" },
  ] as ProjectAgent[];
  const choices = [...repos, { id: "db", name: "db" } as ProjectRepo];
  render(<ExtendTaskRepositories task={{ ...task, model: "gpt-5.5" }} repos={choices} agents={agents} onChanged={vi.fn()} />);
  fireEvent.click(screen.getByText("title"));
  expect(screen.getByText("Sage · gpt-5.5")).toBeInTheDocument();
  expect(screen.getByText("Pixel · gpt-5.5")).toBeInTheDocument();
  expect(screen.getByText("Nova · gpt-5.5")).toBeInTheDocument();
});

it("does not offer an extension where one cannot be made", () => {
  for (const blocked of [{ isMerged: true }, { groupId: "g" }, { ownershipLost: true }]) {
    const { container } = render(
      <ExtendTaskRepositories task={{ ...task, ...blocked }} repos={repos} onChanged={vi.fn()} />
    );
    expect(container).toBeEmptyDOMElement();
  }
});
