# AgentLoop 설계안 (초안)

작성일: 2026-12-08
상태: 제안. 구현 전 검토용.

## 1. 목표

Agent Q의 대화 턴 처리를 **모델 주도 루프**로 바꾼다. 판단(무엇을 할지, 되물을지, 언제 끝낼지)은 모델이 하고, 코드는 안전장치와 실제 상태 확인만 맡는다.

- 기존 `DesktopAgentService.SendAsync`를 고치지 않고 **새 `AgentLoop`를 옆에 만든다.**
- 설정으로 기존 엔진(Legacy)과 새 엔진(Loop)을 고를 수 있게 하고, 새 엔진이 충분해지면 기존 코드를 한 번에 지운다.

### 하지 않는 것

- 턴 의도 분류(`TurnIntentClassifier`), `TaskContract` 번역/검사
- 모델 호출 전 scaffold 계획·되묻기, Local server / Safe scaffold primary path
- 답변 문구 기반 retry, 최종 답변 교체, 답변 버퍼링
- CLI 루프 변경 (범위 밖)

## 2. 전체 흐름

```text
사용자 메시지
  ↓
AgentLoop.RunAsync
  ├─ 시스템 프롬프트 구성 (AgentSystemPrompt + 프로젝트 지침 + ModelProfile)
  ├─ loop (step ≤ MaxSteps)
  │    ├─ 대화 압축 (ConversationCompactor)
  │    ├─ 모델 호출 (streaming, 텍스트는 바로 UI로)
  │    ├─ tool call 없음 → 완료 처리(§5) → 종료
  │    └─ tool call 있음 → ToolExecutionPipeline → 결과를 대화에 추가 → 반복
  └─ AgentLoopResult 반환 (최종 텍스트, 파일 변경, 실행 명령)
```

## 3. 구성 요소

### 3.1 `AgentLoop` (새로 작성)

```csharp
public sealed class AgentLoop
{
    public AgentLoop(
        ILlmProviderFactory providerFactory,   // 기존 CreateProvider 로직을 감싼 것
        AgentToolRegistryFactory toolFactory,
        ToolExecutionPipeline pipeline,
        ConversationCompactor compactor,
        AgentSystemPrompt systemPrompt,
        DesktopDiagnosticsService diagnostics);

    public Task<AgentLoopResult> RunAsync(AgentLoopRequest request, CancellationToken ct);
    public void ClearConversation();
}

public sealed record AgentLoopRequest(
    ProviderConfiguration Config,
    string UserText,
    IReadOnlyList<DesktopAttachment> Attachments,
    string WorkspaceRoot,
    AgentWorkMode WorkMode,
    IPermissionEnforcer PermissionEnforcer,
    DesktopToolCallbacks? Callbacks,
    Action<string>? OnDelta);

public sealed record AgentLoopResult(
    string FinalText,
    IReadOnlyList<FileChangeRecord> FileChanges,
    IReadOnlyList<string> ExecutedCommands,
    AgentLoopStopReason StopReason);   // Completed, MaxSteps, EmptyResponse, Cancelled
```

- 대화 기록(`List<ChatMessage>`)은 `AgentLoop` 인스턴스가 가진다. 지금의 `_messages`와 같다.
- 목표 크기: 루프 본체 300줄 안팎(추정). 분기는 "tool call 있음/없음"과 종료 조건뿐이다.

### 3.2 `ToolExecutionPipeline` (기존 코드에서 추출)

`DesktopAgentService.ExecuteToolsAsync`(약 2455–2700행)에서 다음만 옮긴다.

| 유지 | 근거 |
|---|---|
| 없는 도구 이름을 tool error로 반환, 입력 파싱(`DesktopToolInputParser`) | 모델이 스스로 고칠 수 있게. 깨진 JSON 입력을 오류로 돌려주는 처리는 현재 없으므로 새로 추가 |
| `ToolPermissionPolicy.Evaluate` + `IPermissionEnforcer` 승인 | 안전장치 |
| `CaptureFileSnapshotAsync` → 실행 → `BuildFileChangeRecordAsync` | 파일 변경 기록·되돌리기 |
| `TruncateToolResult` (긴 출력은 파일로 저장) | 컨텍스트 보호 |
| `DesktopSearchRetryService`, `ShellVerificationResultDetector` | 도구 결과 품질, UI 검증 카드 |
| replay 기록, diagnostics, `DesktopToolCallbacks` 호출 | 관측성 |

| 빼는 것 | 이유 |
|---|---|
| `turnIntent` / `taskContract` 인자와 contract evidence | 분류·계약 제거 |
| read-only 반복 차단, edit 전략 반복 차단 | 문구/횟수 휴리스틱. 필요하면 eval 후 재도입 |
| scaffold 충돌 시 루프 중단, 권한 거부 시 scaffold 대체 실행 | 모델이 도구 결과를 보고 판단 |

기존 `DesktopAgentService`도 이 파이프라인을 쓰도록 바꿀 수 있지만, Legacy 엔진은 지울 예정이므로 **복사 후 정리**를 기본으로 한다(공유 리팩터링 비용을 피함).

### 3.3 도구 (`AgentToolRegistryFactory`)

기존 도구는 그대로 등록한다: bash, list_directory, read_file, write_file, create_directory, delete_path, edit_file, grep, glob, web_search, symbol/hybrid/semantic search, MCP 도구, scaffold plan/create/verify.

새 도구 2개:

**`background_process`** — dev 서버처럼 끝나지 않는 명령을 위한 도구. 지금은 `bash`가 종료를 기다리다 timeout(최대 120초)에 걸려 서버가 죽는다.

| action | 동작 |
|---|---|
| `start` | 명령을 백그라운드로 시작, id 반환. `url`을 주면 응답할 때까지 확인 |
| `output` | 최근 stdout/stderr 반환 |
| `stop` | `ProcessTreeTerminator`로 프로세스 트리 종료 |
| `list` | 실행 중인 프로세스 목록 |

- package.json의 dev 서버는 `DesktopLocalServerService.StartAsync/StopAsync`를 재사용해 포트 선택, URL 검증, `.agentq/local-server/session.json` 기록을 유지한다.
- 권한 필요(`RequiresPermission = true`), BashTool과 같은 차단 패턴 적용.

**`todo_write`** — 모델이 작업 목록을 직접 쓰고 갱신한다. 항목: 내용, 상태(pending / in_progress / completed). UI는 기존 run step 영역에 표시. 권한 불필요.

### 3.4 `AgentSystemPrompt` (새로 작성)

짧은 행동 지침만 둔다. 예시 항목:

- 너는 사용자의 workspace에서 일하는 코딩 에이전트다. 도구로 직접 확인하고 직접 고친다.
- 요청이 모호하면 실행 전에 짧게 묻는다. 설명·의견 요청이면 파일을 바꾸지 않는다.
- 코드를 고친 뒤에는 빌드·테스트로 확인하고 결과를 그대로 보고한다.
- 끝나지 않는 명령(dev 서버)은 `background_process`를 쓴다.
- 여러 단계 작업은 `todo_write`로 계획을 유지한다.

추가로 붙는 것:

- workspace 루트의 `AGENTS.md`(없으면 `CLAUDE.md`)를 읽어 프로젝트 지침으로 넣는다. 현재 코드에는 이 기능이 없다.
- 기존 project memory는 짧은 요약만 컨텍스트로 넣는다.
- `ModelProfile`의 추가 지침(§6).

### 3.5 UI 연결

- `DesktopAgentRunWorkflowService`(273행 부근)에서 설정값에 따라 `agentService.SendAsync(...)` 또는 `agentLoop.RunAsync(...)`를 호출한다.
- `DesktopToolCallbacks`는 그대로 쓴다. 새 엔진은 `OnRunStep`에 "Turn intent", "Task contract" 같은 단계를 보내지 않는다.
- 설정 위치: 기존 설정 패널(`Views/SettingsPanel`)에 "Agent engine: Legacy / Loop" 항목 추가. 저장 방식은 구현 시 `MainViewModel`의 설정 저장 경로를 확인해 맞춘다.

## 4. 루프 의사코드

```text
messages.Add(user)
for step in 1..maxSteps:
    messages = compactor.Compact(messages)
    turn = await model.Stream(systemPrompt, messages, tools)   // 텍스트 delta는 즉시 OnDelta
    messages.Add(turn.assistantContent)

    if turn.toolUses is empty:
        return Complete(turn)          // §5

    results = await pipeline.Execute(turn.toolUses)   // 권한, 스냅샷, 기록
    messages.Add(results)
return Stop(MaxSteps)                  // "최대 단계에 도달" 메시지 + 지금까지의 변경 요약
```

- `maxSteps`: 기존 `ResolveMaxToolSteps`와 `OnRequestExtendSteps`(사용자에게 연장 요청)를 유지한다.
- 취소: `CancellationToken`이 모델 호출과 도구 실행 모두에 전달된다.

## 5. 완료 처리

모델이 tool call 없이 답하면 다음만 확인한다. 모두 **실제 상태** 기준이다.

1. **빈 응답**: 텍스트도 tool call도 없으면 `EmptyResponse`로 끝내고 사용자에게 그대로 알린다(재시도 없음).
2. **자동 검증 (ModelProfile에서 켜고 끔)**: 이번 턴에 파일 변경이 있고, 이번 턴에 검증 명령이 실행되지 않았으며, 프로젝트의 검증 명령(project memory 또는 `package.json`/`.csproj` 기준)을 알 수 있으면:
   - 권한 확인 후 검증 명령을 실행한다.
   - 실패하면 출력(잘라서)을 "verification failed" tool 결과 형태로 대화에 넣고 루프를 계속한다.
   - 턴당 최대 2회. 그래도 실패하면 실패 사실을 최종 답변에 덧붙인다.
   - 이것은 답변 문구 추측이 아니라 빌드/테스트 결과라서 오탐이 거의 없다.
3. 최종 텍스트, 파일 변경 목록, replay 저장, confidence 보고(`ReportConfidence` 상당).

## 6. ModelProfile

모델마다 다르게 줄 값을 한곳에 모은다. 턴마다 실행되는 규칙이 아니라 설정이다.

```csharp
public sealed record ModelProfile(
    string Name,
    int MaxSteps,
    int CompactionTokenBudget,
    bool AutoVerify,
    IReadOnlySet<string>? AllowedTools,   // null = 전체
    string? ExtraInstructions);           // 약한 모델용 예시·지침
```

- 기본 프로필 2개로 시작: `strong`(전체 도구, 긴 컨텍스트), `basic`(도구 축소, 짧은 컨텍스트, 사용 예 포함, AutoVerify 켬).
- 모델 이름 → 프로필 매핑은 설정 파일로 둔다. 기존 `DesktopModelRoutingAdvisor`와의 통합 여부는 구현 시 판단한다.
- 어떤 값이 효과 있는지는 eval로 정한다.

## 7. 유지하는 안전장치

- 쓰기·shell·삭제 전 권한 승인 (`ToolPermissionPolicy` + `IPermissionEnforcer`)
- `ToolPathGuard` (workspace 밖 경로 차단)
- BashTool 위험 명령 차단 패턴
- 파일 변경 스냅샷
- Readonly 작업 모드 (정책에서 쓰기 도구 차단)
- scaffold 도구 내부의 `planId`/`planHash` 검증
- 최대 단계 수 제한

## 8. 구현 순서

| 단계 | 내용 | 확인 방법 |
|---|---|---|
| 1 | `ToolExecutionPipeline` 추출 | 기존 ExecuteToolsAsync 테스트 중 해당 부분을 옮겨 통과 |
| 2 | `AgentLoop` + `AgentSystemPrompt` + `AgentLoopResult` | MockService(in-process)로 tool call → 결과 → 최종 답변 흐름 테스트 |
| 3 | `background_process`, `todo_write` 도구 | 시작/출력/중지, 프로세스 트리 종료, session 재사용 테스트 |
| 4 | 설정 토글 + `DesktopAgentRunWorkflowService` 연결 | 앱에서 두 엔진 전환 확인 |
| 5 | 자동 검증 + ModelProfile | 실패하는 빌드에서 피드백 후 수정 흐름 테스트 |
| 6 | 소규모 eval 세트(10~20개)로 Legacy와 비교 | 성공률, 단계 수, 비용 |
| 7 | Loop를 기본값으로 → 충분하면 Legacy 코드 삭제 | 별도 결정 |

1~4가 끝나면 앱에서 새 엔진을 써 볼 수 있다. 각 단계는 별도 커밋으로 나눈다.

## 9. 열린 질문

- **병렬 도구 실행**: 읽기 전용 도구(read/grep/glob)는 병렬 실행이 가능하다. 1차 구현은 순차로 두고, eval 후 추가할지 정한다.
- **prompt caching**: provider별 지원이 달라 `ChatContext`/provider 계층 변경이 필요하다. 1차 범위에서 제외.
- **서브에이전트**: 1차 범위 제외. `AgentLoop`가 재귀 생성 가능한 구조라 나중에 `task` 도구로 붙이기 쉽다.
- **TaskExecutor / MultiAgentOrchestrator**: 새 엔진에서는 쓰지 않는다. 삭제는 7단계에서 결정.
- **Execution lesson 기록**: TaskContract 실패에 묶여 있어 새 엔진에서는 기록되지 않는다. 대체 방식(예: 자동 검증 실패 패턴 기록)은 eval 후 결정.
