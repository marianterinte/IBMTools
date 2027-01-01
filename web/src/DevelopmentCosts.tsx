// ADR-39. Shows observed usage and operator-priced estimates for the active project.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { Link } from 'react-router'
import { deliveryPost, featureDeliveryRequest as request } from './featureDeliveryApi'

type Totals = { calls: number; inputTokens: number; outputTokens: number; missingUsage: number; missingRate: number; historical: number; priced: number; estimatedUsd: number | null }
type Rate = { model: string; inputUsdPerMillion: number; outputUsdPerMillion: number }
type ReferenceRate = Omit<Rate, 'model'> & { longContextAbove?: number | null; longInputUsdPerMillion?: number | null; longOutputUsdPerMillion?: number | null }
type Report = { from: string; to: string; projectFeatures: number; limited: boolean; totals: Totals; knownModels: string[]; activeModel?: string; rates: Rate[];
  referenceRates: Record<string, ReferenceRate>; referenceSource: string; referenceCheckedOn: string;
  features: { featureId?: string; name?: string; totals: Totals }[]; models: { model: string; totals: Totals }[];
  recent: { call: { id: string; featureId?: string; model: string; operation: string; startedAt: string; outcome: string; inputTokens: number | null; outputTokens: number | null }; featureName?: string; estimatedUsd: number | null }[] }

const numbers = new Intl.NumberFormat()
const dollars = new Intl.NumberFormat(undefined, { style: 'currency', currency: 'USD', maximumFractionDigits: 6 })

/** Keeps small nonzero token costs visible without presenting extra precision as an invoice. */
function cost(value: number | null) {
  return value == null ? '—' : value > 0 && value < 0.000001 ? '< $0.000001' : dollars.format(value)
}

/** Displays coverage along with the estimate; an incomplete estimate is never presented as the full cost. */
function UsageTable({ title, heading, rows }: { title: string; heading: string; rows: { id: string; label: React.ReactNode; totals: Totals }[] }) {
  if (!rows.length) return null
  return <section className="panel"><h2>{title}</h2><div className="cost-table-wrap"><table className="cost-table" aria-label={title}>
    <thead><tr><th scope="col">{heading}</th><th scope="col">Calls</th><th scope="col">Input tokens</th><th scope="col">Output tokens</th><th scope="col">Estimated USD</th><th scope="col">Priced</th></tr></thead>
    <tbody>{rows.map(({ id, label, totals }) => <tr key={id}><th scope="row">{label}</th><td>{numbers.format(totals.calls)}</td>
      <td>{numbers.format(totals.inputTokens)}</td><td>{numbers.format(totals.outputTokens)}</td><td>{cost(totals.estimatedUsd)}</td>
      <td>{totals.priced} / {totals.calls}</td></tr>)}</tbody>
  </table></div></section>
}

/** Loads only the local ledger; viewing or refreshing the page does not invoke a model. */
export function DevelopmentCosts({ projectId, days: selectedDays, onDaysChange, canManage }: {
  projectId: string; days: number; onDaysChange: (days: number) => void; canManage: boolean
}) {
  const days = [7, 30, 90].includes(selectedDays) ? selectedDays : 30
  const cache = useQueryClient()
  const modelId = useId()
  const key = ['project', projectId, 'development-costs'] as const
  const path = `/api/v1/projects/${projectId}/monitoring/development-costs`
  const query = useQuery({ queryKey: [...key, days], queryFn: ({ signal }) => request<Report>(`${path}?days=${days}`, { signal }), retry: false })
  const report = query.data
  const [model, setModel] = useState('')
  const selection = report?.knownModels.includes(model) ? model : report?.activeModel || report?.knownModels[0] || ''
  const rate = report?.rates.find(row => row.model === selection)
  const reference = report?.referenceRates[selection]
  const save = useMutation({ mutationFn: (rate: Rate) => request<Rate>(`${path}/rates`, { ...deliveryPost(rate), method: 'PUT' }),
    onSuccess: async () => { await cache.invalidateQueries({ queryKey: key }) } })
  function saveRate(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const fields = new FormData(event.currentTarget)
    if (!selection || save.isPending) return
    save.mutate({ model: selection, inputUsdPerMillion: Number(fields.get('input')), outputUsdPerMillion: Number(fields.get('output')) })
  }
  return <div className="cost-report">
    <section className="panel" aria-label="Development cost summary">
      <div className="panel-heading"><div><h2>Development Costs</h2><p>IBM model usage from Prism, scoped to this project.</p></div></div>
      <div className="button-row">
        <label>Period{' '}<select value={days} onChange={event => onDaysChange(Number(event.target.value))}>
          {[7, 30, 90].map(value => <option key={value} value={value}>Last {value} days</option>)}
        </select></label>
        <button type="button" className="button button-secondary" onClick={() => void query.refetch()} aria-busy={query.isFetching} disabled={query.isFetching}>Refresh usage</button>
      </div>
      {query.isPending ? <p role="status">Loading usage…</p> : null}
      {query.error ? <p role="alert" className="notice error">{query.error.message}</p> : null}
      {report ? <>
        <dl className="cost-kpis">
          <div><dt>Project work items</dt><dd>{numbers.format(report.projectFeatures)}</dd></div>
          <div><dt>Recorded AI calls</dt><dd>{numbers.format(report.totals.calls)}</dd></div>
          <div><dt>Reported input / output tokens</dt><dd>{numbers.format(report.totals.inputTokens)} / {numbers.format(report.totals.outputTokens)}</dd></div>
          <div><dt>Estimated cost (USD)</dt><dd>{cost(report.totals.estimatedUsd)}</dd></div>
        </dl>
        {!report.totals.calls ? <p role="status">No model calls were recorded in this period.</p> : <p>{report.totals.priced} of {report.totals.calls} entries priced.{report.totals.missingUsage ? ` ${report.totals.missingUsage} missing token counts.` : ''}{report.totals.missingRate ? ` ${report.totals.missingRate} missing a model rate.` : ''}</p>}
        {report.limited ? <p className="notice">Totals cover the latest 10,000 entries in this period.</p> : null}
        {report.totals.historical ? <p className="secondary">Includes {report.totals.historical} older saved chat responses with model metadata.</p> : null}
        <p className="secondary">Estimates use reported tokens and the saved project rate or the <a href={report.referenceSource} target="_blank" rel="noreferrer">OpenAI Standard reference rate</a> (checked {report.referenceCheckedOn}). Actual IBM billing can differ. Estimates use the regular input price for all input tokens, without cache discounts. Earlier calls without saved usage cannot be reconstructed.</p>
      </> : null}
    </section>
    {report && report.knownModels.length ? <details className="panel">
      <summary>{canManage ? 'Configure model rates' : 'View model rates'}</summary>
      <p>Rates are in USD per million tokens. Saved project rates override the reference rates.</p>
      <div className="form-field"><label htmlFor={modelId}>Model</label><select id={modelId} value={selection} onChange={event => { setModel(event.target.value); save.reset() }}>
        {report.knownModels.map(id => <option key={id} value={id}>{id}</option>)}
      </select></div>
      {reference ? <p>OpenAI reference: {cost(reference.inputUsdPerMillion)} input / {cost(reference.outputUsdPerMillion)} output.
        {reference.longContextAbove != null && reference.longInputUsdPerMillion != null && reference.longOutputUsdPerMillion != null
          ? ` Above ${numbers.format(reference.longContextAbove)} input tokens per request: ${cost(reference.longInputUsdPerMillion)} input / ${cost(reference.longOutputUsdPerMillion)} output.` : ''}</p>
        : <p>No public reference rate for this model ID.</p>}
      {rate ? <p>Project override: {cost(rate.inputUsdPerMillion)} input / {cost(rate.outputUsdPerMillion)} output (flat rates).</p> : null}
      {canManage ? <>
      <p>Save only if you want to set flat project rates, for example from your IBM contract. This recalculates prior estimates for that model.</p>
      <form key={`${selection}:${rate?.inputUsdPerMillion}:${rate?.outputUsdPerMillion}`} onSubmit={saveRate}>
        <div className="field-grid">
          <label className="form-field">Input · USD / million tokens<input type="number" required name="input" min="0" max="100000" step="0.000001" defaultValue={rate?.inputUsdPerMillion ?? reference?.inputUsdPerMillion} /></label>
          <label className="form-field">Output · USD / million tokens<input type="number" required name="output" min="0" max="100000" step="0.000001" defaultValue={rate?.outputUsdPerMillion ?? reference?.outputUsdPerMillion} /></label>
        </div>
        <button type="submit" className="button button-primary" aria-busy={save.isPending} disabled={save.isPending}>{save.isPending ? 'Saving…' : 'Save rates'}</button>
      </form>
      {save.isSuccess ? <p role="status">Model rates saved.</p> : null}
      {save.error ? <p role="alert" className="notice error">{save.error.message}</p> : null}
      </> : null}
    </details> : null}
    {report ? <>
      <UsageTable title="Usage by model" heading="Model" rows={report.models.map(row => ({ id: row.model, label: <>{row.model}<br />
        <small>{report.rates.some(rate => rate.model === row.model) ? 'Project rate' : report.referenceRates[row.model] ? 'OpenAI reference' : 'No rate'}</small></>, totals: row.totals }))} />
      <UsageTable title="Usage by feature (up to 100 groups)" heading="Feature" rows={report.features.map(row => ({ id: row.featureId ?? 'unassigned',
        label: row.name && row.featureId ? <Link to={`/projects/${projectId}/features/${row.featureId}`}>{row.name}</Link>
          : row.featureId ? 'Removed work item' : 'Project activity / unsaved drafts', totals: row.totals }))} />
      {report.recent.length ? <section className="panel"><h2>Recent calls (up to 50)</h2><div className="cost-table-wrap"><table className="cost-table" aria-label="Recent model calls">
        <thead><tr><th scope="col">Time</th><th scope="col">Activity / feature</th><th scope="col">Model</th><th scope="col">Outcome</th><th scope="col">Input / output</th><th scope="col">Estimated USD</th></tr></thead>
        <tbody>{report.recent.map(({ call, featureName, estimatedUsd }) => <tr key={call.id}>
          <td><time dateTime={call.startedAt}>{new Date(call.startedAt).toLocaleString()}</time></td>
          <td>{call.operation}{featureName ? <><br />{featureName}</> : null}</td><td>{call.model}</td>
          <td>{call.outcome.replace(/([a-z])([A-Z])/g, '$1 $2')}</td>
          <td>{call.inputTokens == null ? '—' : numbers.format(call.inputTokens)} / {call.outputTokens == null ? '—' : numbers.format(call.outputTokens)}</td><td>{cost(estimatedUsd)}</td>
        </tr>)}</tbody>
      </table></div></section> : null}
    </> : null}
  </div>
}
