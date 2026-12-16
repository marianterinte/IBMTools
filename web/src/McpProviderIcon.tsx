export type McpCardId = 'AzureDevOpsBoards' | 'Figma' | 'GitHubProjects' | 'PenpotLocal' | 'GrafanaLocal'

function FigmaMark() {
  return <>
    <path fill="#f24e1e" d="M12 2H8.6a3.4 3.4 0 0 0 0 6.8H12Z" />
    <path fill="#ff7262" d="M12 2h3.4a3.4 3.4 0 0 1 0 6.8H12Z" />
    <path fill="#a259ff" d="M12 8.8H8.6a3.4 3.4 0 0 0 0 6.8H12Z" />
    <circle fill="#1abcfe" cx="15.4" cy="12.2" r="3.4" />
    <path fill="#0acf83" d="M12 15.6H8.6a3.4 3.4 0 1 0 3.4 3.4Z" />
  </>
}

export function McpProviderIcon({ provider }: { provider: McpCardId }) {
  return <span className={`mcp-provider-icon mcp-provider-icon-${provider}`} aria-hidden="true">
    {provider === 'AzureDevOpsBoards' ? <svg viewBox="0 0 24 24" fill="currentColor">
      <path d="M2 8.2 4.6 5l7.1-3v3.2L20 2l2 2.3v15.5L16.2 22l-4.5-4v3l-7.1-3.4-2.6-3.3V8.2Zm3 0v6.1l6.7 1.8v-3.5l6.7 2.2V6.4L5 8.2Z" />
    </svg> : null}
    {provider === 'Figma' ? <svg viewBox="0 0 24 24"><FigmaMark /></svg> : null}
    {provider === 'PenpotLocal' ? <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinejoin="round">
      <path d="m12 3 9 5-9 5-9-5 9-5Z" /><path d="m3 12 9 5 9-5M3 16l9 5 9-5" />
    </svg> : null}
    {provider === 'GrafanaLocal' ? <svg viewBox="0 0 24 24" fill="none" stroke="#ff9830" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
      <path d="M3 3v18h18M6 15l4-5 4 3 6-7M16 6h4v4" />
    </svg> : null}
    {provider === 'GitHubProjects' ? <svg viewBox="0 0 16 16" fill="currentColor">
      <path d="M8 0a8 8 0 0 0-2.53 15.59c.4.07.55-.17.55-.38v-1.49c-2.23.48-2.7-.95-2.7-.95-.36-.92-.89-1.17-.89-1.17-.73-.5.06-.49.06-.49.8.06 1.22.82 1.22.82.72 1.22 1.87.87 2.33.66.07-.52.28-.87.51-1.07-1.78-.2-3.65-.89-3.65-3.96 0-.87.31-1.59.82-2.15-.08-.2-.36-1.01.08-2.12 0 0 .67-.22 2.2.82a7.66 7.66 0 0 1 4 0c1.53-1.04 2.2-.82 2.2-.82.44 1.11.16 1.92.08 2.12.51.56.82 1.28.82 2.15 0 3.08-1.87 3.75-3.66 3.95.29.25.55.74.55 1.49v2.21c0 .21.14.46.55.38A8 8 0 0 0 8 0Z" />
    </svg> : null}
  </span>
}
