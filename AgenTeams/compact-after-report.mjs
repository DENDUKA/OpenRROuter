import { existsSync } from 'node:fs';
import { join } from 'node:path';

export const name = 'orr-team-compact-after-report';
export const inject = ['compaction'];

const reportingMembers = new Set([
  'omniroute-sync', 'omniroute-deploy', 'omniroute-node', 'orr-site', 'orr-site-dev', 'orr-qa', 'orr-docs',
]);

export function apply(ctx) {
  const pending = new WeakSet();

  ctx.on('tools/result', (execution, result) => {
    if (execution.name !== 'agent_teams_send_message' || result.isError) return;

    const agent = execution.agent;
    const cwd = agent?.session.header.cwd;
    const report = execution.arguments?.content;
    const message = result.value;
    if (
      message?.to !== 'captain' || !reportingMembers.has(message.from) ||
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
      const compaction = agent.ctx.get('compaction') ?? ctx.compaction;
      await compaction.compactNow(agent, AbortSignal.timeout(120_000));
    } catch (error) {
      if (error?.code === 'busy') pending.add(agent);
      ctx.logger.warn(`orr-team: compaction failed for ${agent.id} (${error?.code ?? error?.name ?? 'unknown'})`);
    }
  }
}
