import { useTranslations } from "use-intl";
import { Select } from "@/components/ui";
import { usePermissions } from "@/hooks/use-permissions";
import type { Project, ProjectSettings } from "@/lib/types";
import { useProjectSettingsEditor } from "./ProjectSettingsEditor";

export function ProjectBranchSetting({ project }: { project: Project }) {
  const t = useTranslations("dashboard.branchNaming");
  const { has } = usePermissions();
  const { settings, saving, saveSettings, error } = useProjectSettingsEditor(project, t("saveError"));
  const disabled = !has("ProjectsManage") || saving;
  const prefix = settings?.branchPrefix;
  const includeTitle = settings?.includeBranchDescription ?? true;
  const examples = prefix === "auto" ? ["feature", "hotfix", "breaking"] : [prefix];

  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div className="min-w-48 flex-1">
          <label htmlFor="project-branch-prefix" className="text-sm text-gray-300">{t("label")}</label>
          <p className="mt-1 text-xs text-gray-400">{prefix ? t("scope") : t("defaultHint")}</p>
        </div>
        <Select
          id="project-branch-prefix"
          size="sm"
          value={prefix ?? ""}
          disabled={disabled}
          onChange={(e) => saveSettings({
            ...settings,
            branchPrefix: (e.target.value || null) as ProjectSettings["branchPrefix"],
          })}
        >
          <option value="">{t("inherit")}</option>
          <option value="auto">{t("auto")}</option>
          <option value="feature">feature</option>
          <option value="hotfix">hotfix</option>
          <option value="breaking">breaking</option>
        </Select>
      </div>
      {prefix && (
        <>
          {prefix === "auto" && <p className="text-xs text-gray-400">{t("mapping")}</p>}
          <label className="flex items-center gap-2 text-sm text-gray-300">
            <input
              type="checkbox"
              checked={includeTitle}
              disabled={disabled}
              className="accent-cyan-400"
              onChange={(e) => saveSettings({ ...settings, includeBranchDescription: e.target.checked })}
            />
            {t("description")}
          </label>
          <div className="rounded-lg border border-white/10 bg-black/20 p-3" aria-live="polite">
            <p className="mb-1 text-xs text-gray-400">{t("preview")}</p>
            {examples.map((kind) => (
              <code key={kind} className="block break-all text-xs leading-5 text-cyan-300">
                {kind}/COMPLIANCE-1234{includeTitle ? "-add-new-field" : ""}
              </code>
            ))}
          </div>
        </>
      )}
      {error && <p role="alert" className="text-xs text-red-400">{error}</p>}
    </div>
  );
}
