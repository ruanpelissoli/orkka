import { beforeEach, describe, expect, it } from "vitest";
import { render, screen, fireEvent, waitFor } from "@testing-library/react";
import "../mocks/intl";
import { mockApi } from "../mocks/api";
import { TaskWorklog } from "@/components/task/TaskWorklog";
import type { WorklogCard, WorklogEntry } from "@/lib/types";

const card: WorklogCard = {
  ticketKey: "DEMO-5", kind: "jira", account: "Dana", connectionId: "conn-1",
  canLog: true, canCheck: false, dailyLimitMinutes: 480, suggestedMinutes: 120, history: [],
};
function receipt(status: WorklogEntry["status"]): WorklogCard {
  return {
    ...card, canLog: false, canCheck: status === "uncertain",
    history: [{ status, workDate: "2026-03-04", startTime: "10:30", minutes: 75, recordedAt: "2026-03-07T12:00:00Z" }],
  };
}

describe("TaskWorklog", () => {
  beforeEach(() => {
    mockApi.trackers.getWorklog.mockReset();
    mockApi.trackers.confirmWorklog.mockReset();
  });

  it("requires an explicit review of the date and actual duration, then shows the Jira receipt", async () => {
    mockApi.trackers.getWorklog.mockResolvedValueOnce(card).mockResolvedValue(receipt("posted"));
    mockApi.trackers.confirmWorklog.mockResolvedValue(receipt("posted"));
    render(<TaskWorklog taskId="t" canExecute />);
    fireEvent.click(await screen.findByText("open"));
    expect(screen.getByLabelText("actual")).toHaveValue(120);
    expect(screen.getByRole("button", { name: "review" })).toBeDisabled();
    fireEvent.change(screen.getByLabelText("date"), { target: { value: "2026-03-04" } });
    fireEvent.change(screen.getByLabelText("start"), { target: { value: "10:30" } });
    fireEvent.change(screen.getByLabelText("actual"), { target: { value: "481" } });
    expect(screen.getByRole("button", { name: "review" })).toBeDisabled();
    fireEvent.change(screen.getByLabelText("actual"), { target: { value: "75" } });
    fireEvent.click(screen.getByText("review"));
    expect(screen.getByText("Dana")).toBeInTheDocument();
    expect(screen.getByText("2026-03-04 · 10:30 · 75 min")).toBeInTheDocument();
    expect(mockApi.trackers.confirmWorklog).not.toHaveBeenCalled();
    fireEvent.click(screen.getByText("post"));
    expect(await screen.findByText("posted")).toBeInTheDocument();
    expect(screen.queryByText("open")).toBeNull();
    expect(mockApi.trackers.confirmWorklog).toHaveBeenCalledExactlyOnceWith("t", {
      ticketKey: "DEMO-5", connectionId: "conn-1", workDate: "2026-03-04",
      startTime: "10:30", minutes: 75, confirmed: true, checkOnly: false,
    }, expect.any(String));
  });

  it.each(["github", "ado"])("identifies %s entries as local throughout review", async (kind) => {
    mockApi.trackers.getWorklog.mockResolvedValue({ ...card, kind });
    render(<TaskWorklog taskId="t" canExecute />);
    expect(await screen.findByText("localOnly")).toBeInTheDocument();
    fireEvent.click(screen.getByText("open"));
    fireEvent.change(screen.getByLabelText("date"), { target: { value: "2026-03-04" } });
    fireEvent.click(screen.getByText("review"));
    expect(screen.getByText("confirmLocal")).toBeInTheDocument();
    expect(screen.getByText("save")).toBeInTheDocument();
    expect(screen.queryByText("post")).toBeNull();
    fireEvent.click(screen.getByText("edit"));
    fireEvent.click(screen.getByText("cancel"));
    expect(mockApi.trackers.confirmWorklog).not.toHaveBeenCalled();
  });

  it("offers a read-only check for ambiguous submissions", async () => {
    mockApi.trackers.getWorklog.mockResolvedValueOnce(receipt("uncertain")).mockResolvedValue(receipt("existing"));
    mockApi.trackers.confirmWorklog.mockResolvedValue(receipt("existing"));
    render(<TaskWorklog taskId="t" canExecute />);
    fireEvent.click(await screen.findByText("check"));
    await waitFor(() => expect(mockApi.trackers.confirmWorklog).toHaveBeenCalledTimes(1));
    expect(mockApi.trackers.confirmWorklog.mock.calls[0][1].checkOnly).toBe(true);
    expect(await screen.findByText("existing")).toBeInTheDocument();
    expect(screen.queryByText("check")).toBeNull();
    expect(screen.queryByText(/75 min/)).toBeNull();
  });

  it("refreshes on publication and keeps readers from submitting", async () => {
    mockApi.trackers.getWorklog.mockResolvedValueOnce(null).mockResolvedValue(card);
    const { rerender } = render(<TaskWorklog taskId="t" canExecute={false} />);
    await waitFor(() => expect(mockApi.trackers.getWorklog).toHaveBeenCalledOnce());
    expect(screen.queryByText("title")).toBeNull();
    rerender(<TaskWorklog taskId="t" canExecute={false} publishedPrUrl="https://example.test/pull/1" />);
    expect(await screen.findByText("DEMO-5")).toBeInTheDocument();
    expect(screen.queryByText("open")).toBeNull();
  });
});
