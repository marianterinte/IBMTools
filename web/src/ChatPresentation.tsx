// Spec: 03_UI_UX_SPEC. Chat bubbles and safe formatting for assistant replies.
import { lazy, Suspense, type ReactNode } from 'react'

const ChatMarkdown = lazy(() => import('./ChatMarkdown'))

/** Keeps the sent bubble identical while a reply is pending and after it is saved. */
export function ChatUserMessage({ text }: { text: string }) {
  return <div className="chat-user-message">
    <div className="chat-message-header">
      <span className="chat-avatar" aria-hidden="true">
        <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round">
          <circle cx="12" cy="8" r="3.25" />
          <path d="M5.5 20v-1.5a6.5 6.5 0 0 1 13 0V20" />
        </svg>
      </span>
      <span className="chat-speaker">You</span>
    </div>
    <p className="record-text">{text}</p>
  </div>
}

/** Pairs a readable speaker label with Prism’s decorative avatar. */
export function ChatAssistantMessage({ label, waiting = false, children }: { label: string; waiting?: boolean; children: ReactNode }) {
  return <div className={`chat-assistant${waiting ? ' chat-assistant-waiting' : ''}`}>
    <div className="chat-assistant-content">
      <div className="chat-message-header">
        <span className="chat-avatar" aria-hidden="true">
          <svg className="chat-cat" width="22" height="22" viewBox="0 0 24 24" fill="none">
            <path d="M5 12 4.5 5l5 3h5l5-3-.5 7c.7 1 .9 2.1.7 3.3-.5 2.8-3.5 4.7-7.7 4.7s-7.2-1.9-7.7-4.7c-.2-1.2 0-2.3.7-3.3Z" stroke="currentColor" strokeWidth="1.5" strokeLinejoin="round" />
            <g className="chat-cat-eyes" fill="currentColor"><circle cx="9" cy="13.5" r="1.15" /><circle cx="15" cy="13.5" r="1.15" /></g>
            <path d="m11 16 1 .7 1-.7" stroke="currentColor" strokeWidth="1.2" strokeLinecap="round" strokeLinejoin="round" />
          </svg>
        </span>
        <span className="chat-speaker">{label}</span>
      </div>
      {children}
    </div>
  </div>
}

/** Conveys an actual in-flight request, without claiming streaming or a percentage. */
export function ChatWaiting({ intent, verifySources }: { intent: 'ai-chat' | 'feature-facts' | 'grafana-errors'; verifySources: boolean }) {
  return <ChatAssistantMessage label="Prism" waiting>
    <p className="chat-waiting" role="status">
      <span>{intent === 'ai-chat' ? verifySources ? 'Checking sources and preparing the IBM reply…' : 'Waiting for the IBM reply…'
        : intent === 'grafana-errors' ? 'Checking recent Grafana errors…' : verifySources ? 'Checking feature evidence and linked sources…' : 'Reading feature evidence in Prism…'}</span>
      <span className="chat-waiting-dots" aria-hidden="true"><i /><i /><i /></span>
    </p>
  </ChatAssistantMessage>
}

/** Formats model text without HTML, embedded media, or links with unsafe schemes. */
export function ChatReplyText({ text, sourceUrls }: { text: string; sourceUrls?: string[] }) {
  return <div className="chat-reply-text"><Suspense fallback={<p className="record-text">{text}</p>}>
    <ChatMarkdown text={text} sourceUrls={sourceUrls} />
  </Suspense></div>
}
