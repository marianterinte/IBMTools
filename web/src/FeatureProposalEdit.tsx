// Documentation V3/04-lucru-in-echipa.md — revise a local feature after reviewing existing work.
import { useState, type FormEvent } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'
import { type Feature } from './featureRegistry'
import { ProjectBrain } from './ProjectBrain'

/** Preserves the draft and checks related features before saving a changed specification. */
export function FeatureProposalEdit({ projectId, feature }: { projectId: string; feature: Feature }) {
  const [name, setName] = useState(feature.name)
  const [description, setDescription] = useState(feature.description)
  const cache = useQueryClient()
  const save = useMutation({ mutationFn: () => featureDeliveryRequest<Feature>(
    `/api/v1/projects/${projectId}/features/${feature.id}/proposal`, { ...deliveryPost({ name, description, version: feature.version }), method: 'PUT' }),
    onSuccess: () => void cache.invalidateQueries({ queryKey: ['project', projectId] }) })
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    save.mutate()
  }
  return <details className="form-divider"><summary>Edit proposal</summary><form onSubmit={submit}>
    <div className="form-field"><label>Feature title <input value={name} onChange={event => setName(event.target.value)} maxLength={160} required /></label></div>
    <div className="form-field"><label>Expected behavior <textarea value={description} onChange={event => setDescription(event.target.value)} maxLength={2000} rows={4} /></label></div>
    <ProjectBrain projectId={projectId} exclude={feature.id} text={`${name}\n${description}`} />
    <button className="button button-secondary" aria-busy={save.isPending} disabled={save.isPending || (name.trim() === feature.name && description.trim() === feature.description)}>Save proposal</button>
    {save.error ? <p role="alert">{save.error.message}</p> : null}
  </form></details>
}
