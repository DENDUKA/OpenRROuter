import { existsSync } from 'node:fs';
import { join } from 'node:path';

export const name = 'orr-team-compact-after-report';
// Resolve `compaction` at call time instead of declaring inject: the host's
// web profile disables the root compaction backend and mounts one inside each
// agent's isolated preset group, so the hook must look it up per agent and
// must not stay pending waiting for a root-level service.

export function apply(ctx) {
  const pending = new WeakSet();

  ctx.on('tools/result', (execution, result) => {
    if (execution.name !== 'agent_teams_send_message' || result.isError) return;

    const agent = execution.agent;
    const cwd = agent?.session.header.cwd;
    const report = execution.arguments?.content;
    const message = result.value;
    if (
      message?.to !== 'captain' || typeof message.from !== 'string' || message.from.length === 0 || message.from === 'captain' ||
      !['live', 'mailbox'].includes(message.delivered) ||
      typeof report !== 'string' || !report.trimStart().startsWith('Отчёт:') ||
      !cwd || !existsSync(join(cwd, 'AgenTeams', 'orr-team.profile.yml'))
    ) return;

    pending.add(agent);
  }, { global: true });

  ctx.on('agent/status', ({ agent, status }) => {
    if (status !== 'idle' || !pending.delete(agent)) return;

    // Reserve the idle agent before AgentTeams can assign more work or release it.
    void compact(agent);
  }, { global: true });

  async function compact(agent) {
    try {
      const compaction =
        agent.ctx?.get?.('compaction') ??
        ctx.get?.('compaction') ??
        ctx.get?.('agentPresets')?.serviceFor?.(agent, 'compaction');
      if (typeof compaction?.compactNow !== 'function') {
        ctx.logger.warn(`orr-team: compaction service unavailable for ${agent.id}`);
        return;
      }
      await compaction.compactNow(agent, AbortSignal.timeout(120_000));
    } catch (error) {
      if (error?.code === 'busy') pending.add(agent);
      ctx.logger.warn(`orr-team: compaction failed for ${agent.id} (${error?.code ?? error?.name ?? 'unknown'})`);
    }
  }
}
