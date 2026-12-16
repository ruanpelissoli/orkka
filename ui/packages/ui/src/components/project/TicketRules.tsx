import { useState } from "react";
import type { ProjectSettings, TicketRule } from "@/lib/types";

const limits = [
  ["maxSessionTickets", "Tickets per session"],
  ["maxPendingPlans", "Plans awaiting approval"],
  ["maxPendingReviews", "Reviews awaiting approval"],
] as const;
const fieldClass = "min-w-0 rounded-lg border border-white/15 bg-gray-900 px-2 py-1.5";

export function TicketRules({ settings, disabled, save }: {
  settings: ProjectSettings;
  disabled: boolean;
  save: (next: ProjectSettings) => Promise<void>;
}) {
  const [draft, setDraft] = useState<TicketRule>({ field: "label", value: "", mode: "import" });
  const rules = settings.ticketRules ?? [];
  function move(index: number) {
    const next = [...rules];
    [next[index - 1], next[index]] = [next[index], next[index - 1]];
    void save({ ...settings, ticketRules: next });
  }
  return (
    <fieldset disabled={disabled} className="space-y-3 text-sm text-gray-200">
      <legend className="font-semibold">Ticket automation</legend>
      <p className="text-xs leading-relaxed text-gray-400">
        Enable auto-start on your tracker to apply these rules to new tickets. The first exact match wins, ignoring case.
        {rules.length ? " Unmatched tickets wait for a manual start." : " With no rules, project defaults apply."}
        {" "}Work to PR uses agent review and keeps required QA and manual verification.
      </p>
      <ol className="space-y-2">
        {rules.map((rule, index) => (
          <li key={index} className="flex flex-wrap items-center gap-3 rounded-lg bg-white/5 p-2">
            <span className="min-w-0 flex-1 break-words">{index + 1}. {rule.field} = {rule.value} → {rule.mode}</span>
            {index > 0 && <button type="button" className="text-cyan-300" onClick={() => move(index)}>Move up</button>}
            <button type="button" className="text-gray-300" onClick={() => setDraft(rule)}>Copy</button>
            <button type="button" className="text-red-300" onClick={() =>
              void save({ ...settings, ticketRules: rules.filter((_, i) => i !== index) })}>Remove</button>
          </li>
        ))}
      </ol>
      <div className="flex flex-wrap gap-2">
        <select aria-label="Match field" className={fieldClass} value={draft.field}
          onChange={(event) => setDraft({ ...draft, field: event.target.value as TicketRule["field"] })}>
          {["label", "component", "priority", "type", "area"].map((field) => <option key={field}>{field}</option>)}
        </select>
        <input aria-label="Match value" className={fieldClass + " flex-1"} maxLength={100} placeholder="Exact value"
          value={draft.value} onChange={(event) => setDraft({ ...draft, value: event.target.value })} />
        <select aria-label="Automation mode" className={fieldClass} value={draft.mode}
          onChange={(event) => setDraft({ ...draft, mode: event.target.value as TicketRule["mode"] })}>
          <option value="import">Import only</option>
          <option value="plan">Plan for approval</option>
          <option value="work">Work to PR</option>
        </select>
        <button type="button" className="text-cyan-300 disabled:opacity-40" disabled={!draft.value.trim() || rules.length >= 50}
          onClick={() => void save({ ...settings, ticketRules: [...rules, { ...draft, value: draft.value.trim() }] })}>
          Add rule
        </button>
      </div>
      <label className="flex items-center gap-2">
        <input type="checkbox" checked={settings.scheduledIntake ?? false}
          onChange={(e) => void save({ ...settings, scheduledIntake: e.target.checked })} />
        Wait for an Autopilot session before auto-starting new tickets
      </label>
      <label className="flex items-center gap-2">
        <input type="checkbox" checked={settings.holdExternalBlockers ?? false}
          onChange={(e) => void save({ ...settings, holdExternalBlockers: e.target.checked })} />
        Hold new tasks with unresolved external blockers
      </label>
      <p className="text-xs text-gray-400">Pause new starts at these limits. Leave a field empty for no limit.</p>
      <div className="grid gap-3 sm:grid-cols-3">
        {limits.map(([key, label]) => (
          <label key={key + String(settings[key])} className="text-xs">{label}
            <input type="number" min={1} max={1000} defaultValue={settings[key] ?? ""} placeholder="Unlimited"
              className={fieldClass + " mt-1 w-full"} onBlur={(event) => {
                const el = event.currentTarget;
                if (!el.validity.valid) { el.value = String(settings[key] ?? ""); return; }
                const value = el.value === "" ? null : el.valueAsNumber;
                if (value !== (settings[key] ?? null)) void save({ ...settings, [key]: value });
              }} />
          </label>
        ))}
      </div>
    </fieldset>
  );
}
