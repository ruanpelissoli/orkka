import { useEffect, useState } from "react";
import { Link } from "@/i18n/navigation";
import { useClientApi } from "@/hooks/use-client-api";
import { useDocumentTitle } from "@/hooks/use-document-title";
import { api, type Delivery } from "@/lib/api";

export default function PullsPage() {
  useDocumentTitle("Pull requests");
  const withToken = useClientApi();
  const [report, setReport] = useState<Delivery | null>(null);
  const [error, setError] = useState(false);
  useEffect(() => {
    let alive = true;
    const refresh = () => withToken((token) => api.delivery.list(token)).then((next) => {
      if (alive) { setReport(next); setError(false); }
    }, () => { if (alive) setError(true); });
    void refresh();
    const interval = window.setInterval(() => void refresh(), 60000);
    return () => { alive = false; window.clearInterval(interval); };
  }, [withToken]);

  return (
    <main className="mx-auto max-w-5xl space-y-6 p-5 lg:p-9">
      <header>
        <h1 className="font-display text-2xl font-bold text-white">Pull requests</h1>
        <p className="mt-1 text-sm text-gray-400">Open work and changes integrated in the last 30 days. One row per pull request.</p>
      </header>
      {error && <p role="alert" className="text-amber-300">Could not refresh. Retrying in a minute.</p>}
      {!report && !error && <p>Loading pull requests…</p>}
      {report && <>
        <dl className="grid grid-cols-2 gap-3 md:grid-cols-4">
          {[
            ["Open", report.pulls.filter((p) => p.state === "Open" || p.state === "Needs attention").length],
            ["Integrated incl. local", report.merged], ["First pass", report.firstPass + " / " + report.merged],
            ["Median to review", report.minutesToReview == null ? "—" : report.minutesToReview + " min"],
          ].map(([key, value]) => <div key={key} className="rounded-xl border border-white/10 bg-white/[.03] p-4">
            <dt className="text-xs text-gray-400">{key}</dt><dd className="mt-1 text-xl font-medium text-white">{value}</dd>
          </div>)}
        </dl>
        <p className="text-xs text-gray-400">{report.followUps} changes with a follow-up. First pass counts integrations without repeat reviews, fixes to checks or follow-ups. Review time starts at pickup.</p>
        {report.pulls.length === 0 && <p className="rounded-xl border border-dashed border-white/10 p-8 text-center text-gray-400">Published pull requests will appear here.</p>}
        <ul className="divide-y divide-white/10">
          {report.pulls.map((pr) => (
            <li key={pr.url} className="flex items-start gap-4 py-4">
              <div className="min-w-0 flex-1">
                <Link className="font-medium text-gray-100 hover:text-cyan-300" href={"/p/" + pr.projectId + "/tasks/" + pr.number}>{pr.title}</Link>
                <p className="mt-1 text-xs text-gray-400">{pr.members > 1 && pr.members + " tasks · "}
                  {pr.forgeCheckFailed ? "Refresh failed · showing last known state" :
                    pr.forgeCheckedAt ? "Checked " + new Date(pr.forgeCheckedAt).toLocaleString() : "Awaiting first check"}</p>
                {pr.forgeFeedback && <p className="mt-2 line-clamp-3 text-sm text-amber-300">{pr.forgeFeedback}</p>}
              </div>
              <span className="text-xs text-gray-300">{pr.state}</span>
              {pr.url.startsWith("https://") && <a className="text-sm text-cyan-300" href={pr.url} target="_blank" rel="noreferrer">View PR ↗</a>}
            </li>
          ))}
        </ul>
      </>}
    </main>
  );
}
