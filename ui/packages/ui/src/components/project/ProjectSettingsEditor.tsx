import { createContext, useContext, useState, type ReactNode } from "react";
import { useClientApi } from "@/hooks/use-client-api";
import { api } from "@/lib/api";
import type { Project, ProjectSettings } from "@/lib/types";

function useDraft(project: Project) {
  return useState({ settings: project.settings, saving: false });
}

const Editor = createContext<ReturnType<typeof useDraft> | null>(null);

/** The API replaces the entire settings object. A language change and a pipeline
 * toggle on the same page must both include the most recent branch selection. */
export function ProjectSettingsEditor({ project, children }: { project: Project; children: ReactNode }) {
  return <Editor.Provider value={useDraft(project)}>{children}</Editor.Provider>;
}

export function useBranchOverride() {
  return !!useContext(Editor)?.[0].settings?.branchPrefix;
}

export function useProjectSettingsEditor(project: Project, saveError: string) {
  const withToken = useClientApi();
  const standalone = useDraft(project);
  const [{ settings, saving }, setDraft] = useContext(Editor) ?? standalone;
  const [error, setError] = useState<string | null>(null);

  async function saveSettings(next: ProjectSettings) {
    setDraft({ settings: next, saving: true });
    setError(null);
    try {
      await withToken((token) => api.projects.update(project.id, { settings: next }, token));
      setDraft({ settings: next, saving: false });
    } catch {
      setDraft({ settings, saving: false });
      setError(saveError);
    }
  }

  return { settings, saving, saveSettings, error };
}
