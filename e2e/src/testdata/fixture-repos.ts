/**
 * The two fixture apps under fixtures/repos. They are no longer published anywhere: each test
 * seeds a local bare remote from one of them (src/testdata/bare-remote.ts) or copies one into a
 * local folder (src/testdata/local-folder.ts).
 *
 * Fixture commands require approval in the sandbox, just like any other repository.
 * Use src/runner/commands.ts when a spec needs an approved command.
 */
export interface FixtureRepo {
  key: "web" | "api";
  /** Folder under fixtures/repos. */
  dir: string;
  defaultBranch: string;
  /** Path of the file the standard agent task edits. */
  targetFile: string;
  /** Substring that must appear in `targetFile` after the standard task lands. */
  featureListMarker: string;
  /** Setup command (null when the fixture needs none). */
  setupCommand: string | null;
  /** Check command. */
  checkCommand: string;
  runPort: number;
}

export const fixtureRepos: Record<"web" | "api", FixtureRepo> = {
  web: {
    key: "web",
    dir: "orkka-e2e-fixture-web",
    defaultBranch: "main",
    targetFile: "app/features.ts",
    featureListMarker: "export const features",
    setupCommand: "npm install",
    checkCommand: "npm run lint && npm test",
    runPort: 3000,
  },
  api: {
    key: "api",
    dir: "orkka-e2e-fixture-api",
    defaultBranch: "main",
    targetFile: "src/features.js",
    featureListMarker: "features",
    setupCommand: null,
    checkCommand: "npm test",
    runPort: 4000,
  },
};

/** The standard, tiny, verifiable agent task. */
export function standardTask(repo: FixtureRepo, token: string) {
  return {
    title: `Add feature entry "${token}"`,
    description: [
      `Add a new entry with the exact text "${token}" to the features list in \`${repo.targetFile}\`.`,
      "Do not change anything else. Keep the existing entries and their order. Run the project's check command before finishing.",
      "This is an automated end-to-end test of the Orkka pipeline; the change is intentionally trivial.",
    ].join("\n\n"),
  };
}
