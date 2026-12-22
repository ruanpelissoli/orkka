import { describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import "../mocks/navigation";
import "../mocks/intl";
import "../mocks/i18n-navigation";
import "../mocks/signalr";
import { mockApi } from "../mocks/api";
import { renderWithPermissionsAsync } from "../render-with-permissions";
import { ToastProvider } from "@/components/ui";
import type { ProjectRepo } from "@/lib/types";
import { RepoFileBrowser } from "@/app/[locale]/(dashboard)/p/[projectId]/repos/RepoFileBrowser";

// Only the management action is needed here. The file browser loads branch and tree data.
vi.mock("@/components/repos/RepoHubLayout", () => ({
  RepoHubLayout: ({ addAction }: { addAction: React.ReactNode }) => addAction,
}));

const repo: ProjectRepo = {
  id: "repo-1", projectId: "proj-1", name: "database-scripts-and-procedures",
  gitUrl: "https://github.com/example/database-scripts-and-procedures.git",
  defaultBranch: "release/database-v2", provider: "github", workspaceStatus: "active",
  cardColor: "#6366f1", setupCommand: "", qaRunCommand: "", buildCommand: "", checkCommand: "",
  createdAt: "2026-01-01T00:00:00Z",
};

describe("Manage Repositories", () => {
  it("uses a large responsive modal and keeps long source information alongside the controls", async () => {
    await renderWithPermissionsAsync(<ToastProvider><RepoFileBrowser repos={[repo]} projectId="proj-1" /></ToastProvider>);
    fireEvent.click(screen.getByText("manage"));
    const heading = await screen.findByText("manageTitle");
    expect(heading.parentElement?.parentElement).toHaveClass("md:max-w-6xl");
    expect(heading.parentElement?.parentElement).not.toHaveClass("md:max-w-lg");
    const source = screen.getByText(repo.gitUrl, { selector: "p" });
    expect(source).toHaveClass("[overflow-wrap:anywhere]");
    expect(source).not.toHaveClass("truncate");
    expect(screen.getByTitle(repo.defaultBranch)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "workspaceSettings" })).toBeEnabled();
  });

  it("loads and updates only the chosen repository, with a searchable list of branches", async () => {
    const repos = ["main", "master", "staging"].map((defaultBranch, index) => ({
      ...repo, id: "r" + index, name: ["web", "database", "api"][index], defaultBranch,
    }));
    mockApi.repoHistory.branches.mockResolvedValueOnce(
      ["master", "release/foo", "next", "dev", "test", "preview", "release/v2"].map((name) => ({ name }))
    );
    mockApi.repos.update.mockResolvedValueOnce({ ...repos[1], defaultBranch: "release/v2" });
    await renderWithPermissionsAsync(<ToastProvider><RepoFileBrowser repos={repos} projectId="proj-1" /></ToastProvider>);
    fireEvent.click(screen.getByText("manage"));
    const panel = within((await screen.findByText("manageTitle")).parentElement!.parentElement!);
    expect(panel.getAllByText("heading")).toHaveLength(3);
    expect(mockApi.repoHistory.branches).not.toHaveBeenCalled();
    fireEvent.click(panel.getByTitle("master"));
    const input = await panel.findByRole("searchbox");
    expect(mockApi.repoHistory.branches).toHaveBeenCalledWith("proj-1", "r1", expect.anything());
    fireEvent.change(input, { target: { value: "V2" } });
    expect(panel.queryByText("release/foo")).not.toBeInTheDocument();
    fireEvent.click(panel.getByText("release/v2"));
    await waitFor(() => expect(mockApi.repos.update).toHaveBeenCalledWith(
      "proj-1", "r1", { defaultBranch: "release/v2" }, expect.anything()
    ));
    expect(mockApi.repos.update).toHaveBeenCalledTimes(1);
    expect(panel.getByTitle("main")).toBeInTheDocument();
    expect(panel.getByTitle("staging")).toBeInTheDocument();
  });

  it("retries a failed branch lookup when reopened", async () => {
    mockApi.repoHistory.branches.mockRejectedValueOnce(new Error("unavailable"))
      .mockResolvedValueOnce([{ name: "staging" }]);
    await renderWithPermissionsAsync(<ToastProvider><RepoFileBrowser repos={[repo]} projectId="proj-1" /></ToastProvider>);
    fireEvent.click(screen.getByText("manage"));
    const trigger = await screen.findByTitle(repo.defaultBranch);
    fireEvent.click(trigger);
    expect(await screen.findByRole("alert")).toHaveTextContent("loadFailed");
    fireEvent.click(trigger);
    fireEvent.click(trigger);
    expect(await screen.findByText("staging")).toBeInTheDocument();
  });
});
