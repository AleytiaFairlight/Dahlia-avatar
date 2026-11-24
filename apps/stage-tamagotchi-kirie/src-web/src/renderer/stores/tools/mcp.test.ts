import type { Tool } from '@xsai/shared-chat'

import { useLlmToolsStore } from '@proj-airi/stage-ui/stores/ai/chat-llm/tools'
import { useLlmToolsetPromptsStore } from '@proj-airi/stage-ui/stores/ai/chat-llm/toolset-prompts'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'

const invokeMocks = vi.hoisted(() => ({
  callMcpTool: vi.fn(async () => ({
    content: [{ type: 'text', text: 'ok' }],
    isError: false,
  })),
  getRuntimeStatus: vi.fn(async () => ({ servers: [{ name: 'filesystem', state: 'running' }] })),
  listMcpTools: vi.fn(async () => [{
    serverName: 'filesystem',
    name: 'filesystem::search',
    toolName: 'search',
    description: 'Search files.',
    inputSchema: {
      type: 'object',
      properties: {},
    },
  }]),
}))

vi.mock('@proj-airi/stage-host-context', () => ({
  useHostEventaInvoke: (event: { receiveEvent?: { id?: string } }) => {
    if (event?.receiveEvent?.id === 'eventa:invoke:electron:mcp:list-tools-receive')
      return invokeMocks.listMcpTools
    if (event?.receiveEvent?.id === 'eventa:invoke:electron:mcp:call-tool-receive')
      return invokeMocks.callMcpTool
    if (event?.receiveEvent?.id === 'eventa:invoke:electron:mcp:get-runtime-status-receive')
      return invokeMocks.getRuntimeStatus

    throw new Error(`Unexpected eventa invoke: ${JSON.stringify(event)}`)
  },
}))

describe('useTamagotchiMcpToolsStore', async () => {
  const { useTamagotchiMcpToolsStore } = await import('./mcp')

  beforeEach(() => {
    setActivePinia(createPinia())
    invokeMocks.listMcpTools.mockClear()
    invokeMocks.callMcpTool.mockClear()
    invokeMocks.getRuntimeStatus.mockClear()
  })

  it('loads MCP tools, proxies execution, and clears them from the shared llm-tools store', async () => {
    const llmToolsStore = useLlmToolsStore()
    const llmToolsetPromptsStore = useLlmToolsetPromptsStore()
    const store = useTamagotchiMcpToolsStore()
    const toolOptions = {} as Parameters<Tool['execute']>[1]

    await store.refresh()

    const mcpDefinitions = llmToolsStore.tools.filter(tool => tool.id.startsWith('mcp:'))
    const listTools = llmToolsStore.getToolsByNames('builtIn_mcpListTools')[0]
    const callTool = llmToolsStore.getToolsByNames('builtIn_mcpCallTool')[0]

    expect(mcpDefinitions).toEqual([
      expect.objectContaining({
        id: 'mcp:builtIn_mcpListTools',
        function: expect.objectContaining({ name: 'builtIn_mcpListTools' }),
        defaultActive: false,
        requiresExplicitSelection: true,
      }),
      expect.objectContaining({
        id: 'mcp:builtIn_mcpCallTool',
        function: expect.objectContaining({ name: 'builtIn_mcpCallTool' }),
        defaultActive: false,
        requiresExplicitSelection: true,
      }),
    ])
    expect(llmToolsStore.activeTools).toEqual([])
    expect(JSON.stringify(llmToolsStore.$state)).not.toContain('execute')

    // The agent-execution toolset prompt is registered while servers run.
    expect(llmToolsetPromptsStore.promptsByProvider['mcp-tools']?.map(prompt => prompt.id)).toEqual(['agent-execution'])

    const listResult = await listTools?.execute({}, toolOptions)
    const callResult = await callTool?.execute({
      name: 'filesystem::search',
      arguments: JSON.stringify({ query: 'hello', limit: 10 }),
    }, toolOptions)

    expect(invokeMocks.getRuntimeStatus).toHaveBeenCalledTimes(1)
    expect(invokeMocks.listMcpTools).toHaveBeenCalledTimes(2)
    expect(invokeMocks.callMcpTool).toHaveBeenCalledWith({
      name: 'filesystem::search',
      arguments: { query: 'hello', limit: 10 },
    })
    expect(listResult).toEqual([{
      serverName: 'filesystem',
      name: 'filesystem::search',
      toolName: 'search',
      description: 'Search files.',
      inputSchema: {
        type: 'object',
        properties: {},
      },
    }])
    expect(callResult).toEqual({
      content: [{ type: 'text', text: 'ok' }],
      isError: false,
    })

    store.dispose()

    expect(llmToolsStore.tools.filter(tool => tool.id.startsWith('mcp:'))).toEqual([])
    expect(llmToolsetPromptsStore.promptsByProvider['mcp-tools']).toBeUndefined()
  })

  it('clears the toolset prompt when no MCP server runs', async () => {
    const llmToolsetPromptsStore = useLlmToolsetPromptsStore()
    const store = useTamagotchiMcpToolsStore()

    invokeMocks.getRuntimeStatus.mockResolvedValueOnce({ servers: [] })
    invokeMocks.listMcpTools.mockResolvedValueOnce([])

    await store.refresh()

    expect(llmToolsetPromptsStore.promptsByProvider['mcp-tools']).toBeUndefined()
  })
})
