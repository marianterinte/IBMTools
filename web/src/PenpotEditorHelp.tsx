import { useState } from 'react'

/** Exact setup steps for either design flow, independent of the Penpot account check. */
export function PenpotEditorHelp({ url, open, retry }: { url: string; open?: boolean; retry: string }) {
  const [copyStatus, setCopyStatus] = useState<'copying' | 'copied' | 'failed'>()
  const manifestUrl = 'http://localhost:4400/manifest.json'
  async function copyManifest() {
    setCopyStatus('copying')
    try { await navigator.clipboard.writeText(manifestUrl); setCopyStatus('copied') }
    catch { setCopyStatus('failed') }
  }
  return <details open={open || undefined}>
    <summary>How to connect the Penpot editor</summary>
    <ol className="compact-list">
      <li><a href={url} target="_blank" rel="noreferrer">Open the Penpot destination</a>. If it opens a project, open its design file. Create a file only if the project has none.</li>
      <li>In the file, go to <strong>Plugins (Ctrl+Alt+P)</strong>. First time only: paste <code>{manifestUrl}</code> into <strong>Write a plugin URL</strong>, then choose <strong>Install → Allow</strong>.</li>
      <li>In <strong>Penpot MCP Plugin</strong>, choose <strong>Open → Connect MCP Server</strong>. Once you see <strong>Disconnect MCP Server</strong>, leave that tab open. Keep only one Penpot tab connected.</li>
      <li>Return to Prism and click <strong>{retry}</strong>. Prism will show the exact page before you approve creating the frame.</li>
    </ol>
    <button type="button" className="button button-secondary" aria-busy={copyStatus === 'copying'} disabled={copyStatus === 'copying'}
      onClick={() => void copyManifest()}>Copy plugin URL</button>
    {copyStatus === 'copied' || copyStatus === 'failed' ? <p role="status">{copyStatus === 'copied' ? 'Plugin URL copied.' : 'Could not copy. Select the URL above.'}</p> : null}
  </details>
}
