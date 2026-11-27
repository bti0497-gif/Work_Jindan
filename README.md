# Jindan modular workbench — ROADMAP66

사내 WPF 진단앱의 설치본 생성, 전용 OAuth 설정 및 모듈 패치 게시 방법은 [첫 배포 운영 절차](docs/first-deployment.md)에 있습니다.

Report Studio is developed in the separate private repository
[bti0497-gif/ReportStudio](https://github.com/bti0497-gif/ReportStudio), locally
`F:/jindan-report-studio`. The WPF host consumes a verified integration package,
not its source projects; see [integration instructions](docs/report-studio79.md).
It opens through the authenticated WPF host and a parent-bound session. The older
WinForms report sources here remain a compatibility baseline; new report work
belongs in ReportStudio. Editing UI migration and Kordoc remain follow-up work.

Current UI development: [WPF startup76](docs/wpf-startup76.md), a separate native
WPF + WPF UI host with login and project-picker DLLs connected to the existing
Firebase service. Use `Jindan.Wpf.slnx` for this limited startup implementation.
No WPF deployment package is produced; the existing WinForms workbench below
and its report functionality remain preserved.

Latest refinement: [project chooser and .tzprj connection files77](docs/project-files77.md)
adds muted surfaces, cancellable project switching and small connection-file
open/save. The additive connection-metadata rules were deployed to `work-jindan`
on 2026-11-09 after 32 synthetic permission checks; active source was verified.
The real project save/import/re-export check passed on the same day; the source
project remained unchanged. Drive/report targets on that project are not yet configured.
The follow-up UI refinement78 uses a consistent "프로젝트 열기" title and
project-name/file-path columns, remembers user-selected file locations locally,
and reuses accessible existing projects when reopening known files. The shell
starts maximized with normal maximize/restore/resize controls available.
69 synthetic startup/file/UI checks pass; see the latest section of the same document.

Windows x64 .NET 10 WinForms workbench with nine explicitly loaded feature
packages. Business documents use MDI; Report Studio switches to a dedicated
workspace that preserves its open document when returning to business screens.
The current shell has one menu row and DLL-provided sidebar navigation; see
[navigation 73](docs/navigation73.md) and [UI simplification 72](docs/simple-ui72.md).
Native business modules use shared contracts and the local repository;
report layout and CAD currently use isolated, bounded Node workers. This is not
a pure C# PDF/HWPX renderer or approval for company report production.

The original `F:/jindan` is a read-only baseline. Work here, never in its backup.
No old credentials, session or user workspace is included. No cloud service or
paid AI provider is enabled. `reportReady=false`, `supervisorAccepted=false`.

## Development priorities

- [보고서 분석과 현장 조사 준비 개발 로드맵 초안](docs/future-report-workflow-roadmap-20261106.md)
  records the proposed registrant/discipline workflow for further review.
  The immediate priority is Drive file management and the Firebase board.
  AI API/login integration is deferred until the roadmap is agreed and needed.
  This planning document does not change frozen handoff evidence or enable cloud services.

## Review and build

- Current development: [native Drive/Firebase read connections71](docs/cloud-read71.md).
  This adds explicit session connections and diagnostics to the native modular app.
  FINAL70 below remains an immutable historical candidate, not the new development build.

- Current EXECUTE70 candidate, scoped implementation and exact self-tests:
  [handoff/FINAL70.md](handoff/FINAL70.md), [docs/run-review70.md](docs/run-review70.md).
  [handoff/REMAINING70.json](handoff/REMAINING70.json) separates missing real
  providers, native preservation and company acceptance from local test results.
  Complete source70 and a verified source ZIP are identified in that handoff.
- Historical REVIEW69 revision and exact evidence: [handoff/FINAL69.md](handoff/FINAL69.md).
  R4 and rejected R5 are preserved history; R6 received scoped synthetic
  independent review. Its result is not transferred to a new candidate, and
  company/native-report acceptance remains pending.
  Historical ROADMAP66 handoff: [handoff/FINAL66.md](handoff/FINAL66.md).
- Progress and machine-readable gates: [handoff/STATUS66.json](handoff/STATUS66.json).
- Run and local update instructions: [docs/run-review66.md](docs/run-review66.md).
- Feature coverage and deliberate native interaction changes:
  [docs/feature-parity66.md](docs/feature-parity66.md).
- Architecture and dependency rules: [docs/architecture66.md](docs/architecture66.md),
  [docs/adr66.md](docs/adr66.md).
- Contracts and report worker: [docs/report-adapter66.md](docs/report-adapter66.md),
  [docs/worker-protocol66.md](docs/worker-protocol66.md).
- New-copy migration and backup scopes: [docs/migration66.md](docs/migration66.md).
- Per-feature patch and rollback: [docs/module-patch66.md](docs/module-patch66.md).

From this folder, with the already verified project-local SDK:

```powershell
& ./tools/dotnet.ps1 build Jindan.sln -c Release
node tools/run-checks66.mjs
```

The headless command records actual command/time/count/exit/log receipts. Native
GUI and exact product patch checks have separate evidence; headless success must
not be represented as their success. SDK/runtime provenance, initial automatic
development-certificate message and process-only safeguards are documented in
[docs/sdk66.md](docs/sdk66.md) and
[docs/sdk-first-run-observation66.md](docs/sdk-first-run-observation66.md).

Dependencies are pinned in `package-lock.json`; .NET projects use local BCL/ref
packs and a NuGet configuration with no remote source. Do not copy the original
node_modules or regenerate frozen test goldens to hide a mismatch. The worker in
`src/Jindan.Report.Worker/engine` is now the preserved WinForms compatibility baseline;
new Report Studio engine work belongs in the independent ReportStudio repository.
Historical provenance and source hashes remain under `migration/` and `handoff/`.

## Independent acceptance still required

The supervisor owns native Hancom review. Exact generated file SHA, original font
selection/retention, source metadata loss, tab changes, object editability,
picture-save settings and real current measurements/engineering decisions remain
separate gates. Never treat retained historical measurements as current data or
programmatic review acknowledgement as human approval. No commit, push, upload,
font installation or paid-provider setting change is part of this work.
The explicitly approved additive Firestore rules deployment is recorded in
[project-files77](docs/project-files77.md); it does not change these report gates.
