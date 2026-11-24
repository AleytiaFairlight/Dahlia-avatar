import type { ExecutableTool } from '@proj-airi/stage-ui/stores/ai/chat-llm/tools'

import { useHostEventaInvoke } from '@proj-airi/stage-host-context'
import { bundledTerminalServerName } from '@proj-airi/stage-shared/terminal-approval'
import { useLlmToolsStore } from '@proj-airi/stage-ui/stores/ai/chat-llm/tools'
import { useLlmToolsetPromptsStore } from '@proj-airi/stage-ui/stores/ai/chat-llm/toolset-prompts'
import { TOOL_ICONS } from '@proj-airi/stage-ui/tools/icons'
import { createMcpTools, MCP_AGENT_EXECUTION_PROMPT } from '@proj-airi/stage-ui/tools/mcp'
import { defineStore } from 'pinia'

import { electronMcpCallTool, electronMcpGetRuntimeStatus, electronMcpListTools } from '../../../shared/eventa'

export const useTamagotchiMcpToolsStore = defineStore('tamagotchi-mcp-tools', () => {
  const llmToolsStore = useLlmToolsStore()
  const llmToolsetPromptsStore = useLlmToolsetPromptsStore()
  const listMcpTools = useHostEventaInvoke(electronMcpListTools)
  const getRuntimeStatus = useHostEventaInvoke(electronMcpGetRuntimeStatus)
  const callMcpTool = useHostEventaInvoke(electronMcpCallTool)
  const toolIdPrefix = 'mcp:'
  let refreshGeneration = 0

  function registeredToolIds() {
    return llmToolsStore.tools
      .filter(tool => tool.id.startsWith(toolIdPrefix))
      .map(tool => tool.id)
  }

  async function refresh() {
    const generation = ++refreshGeneration
    const [status, catalog] = await Promise.all([
      getRuntimeStatus().catch(() => undefined),
      listMcpTools().catch(() => undefined),
    ])
    const proxyServers = [...new Set([
      ...(status?.servers.filter(server => server.state === 'running').map(server => server.name) ?? []),
      ...(catalog?.map(tool => tool.serverName) ?? []),
    ])].filter(serverName => serverName !== bundledTerminalServerName)
    const tools = await createMcpTools({
      // The Kirie list-tools contract carries no per-server filter. The proxy
      // tools fetch the whole catalog and select from it themselves.
      listTools: () => listMcpTools(),
      callTool: payload => callMcpTool(payload),
    }, {
      servers: status?.servers.filter(server => server.state === 'running').map(server => server.name),
      direct: catalog,
      proxyServers,
      proxy: proxyServers.length ? 'explicit' : 'none',
    })

    if (generation !== refreshGeneration)
      return

    const hasRunningMcp = Boolean(status?.servers.some(server => server.state === 'running') || catalog?.length)
    if (hasRunningMcp) {
      llmToolsetPromptsStore.registerToolsetPrompts('mcp-tools', [{
        id: 'agent-execution',
        title: 'Agent execution',
        content: MCP_AGENT_EXECUTION_PROMPT,
      }])
    }
    else {
      llmToolsetPromptsStore.clearToolsetPrompts('mcp-tools')
    }

    llmToolsStore.removeToolsByIds(...registeredToolIds())
    llmToolsStore.addTools(...tools.map(tool => ({
      ...tool,
      icon: TOOL_ICONS.mcp,
      id: `${toolIdPrefix}${tool.function.name}`,
    } satisfies ExecutableTool)))
  }

  function dispose() {
    refreshGeneration++
    llmToolsStore.removeToolsByIds(...registeredToolIds())
    llmToolsetPromptsStore.clearToolsetPrompts('mcp-tools')
  }

  return {
    dispose,
    refresh,
  }
}, {
  synced: {
    actions: ['dispose', 'refresh'],
    state: false,
  },
})
