import { describe, expect, it, vi } from "vitest";
import { fireEvent, screen } from "@testing-library/react";
import "../mocks/navigation";
import "../mocks/intl";
import "../mocks/i18n-navigation";
import "../mocks/signalr";
import "../mocks/api";
import { renderWithPermissionsAsync } from "../render-with-permissions";
import { ToastProvider } from "@/components/ui";
import type { ProjectRepo } from "@/lib/types";
import { RepoFileBrowser } from "@/app/[locale]/(dashboard)/p/[projectId]/repos/RepoFileBrowser";

// Only the management action is needed here. The file browser loads branch and tree data.
vi.mock("@/components/repos/RepoHubLayout", () => ({
  RepoHubLayout: ({ addAction }: { addAction: React.ReactNode }) => addAction,
}));

describe("Manage Repositories", () => {
  it("uses a large responsive modal and keeps long source information alongside the controls", async () => {
    const repo: ProjectRepo = {
      id: "repo-1", projectId: "proj-1", name: "database-scripts-and-procedures",
      gitUrl: "https://github.com/example/database-scripts-and-procedures.git",
      defaultBranch: "release/database-v2", provider: "github", workspaceStatus: "active",
      cardColor: "#6366f1", setupCommand: "", qaRunCommand: "", buildCommand: "", checkCommand: "",
      createdAt: "2026-01-01T00:00:00Z",
    };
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
});
