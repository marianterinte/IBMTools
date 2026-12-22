// Spec: 03_UI_UX_SPEC. Presentation labels for recorded MCP profile states.
export const mcpProfileStatusLabels: Record<string, string> = {
  NotChecked: 'Not checked', Connected: 'Connected to MCP', Disabled: 'Disabled', EndpointRequired: 'Organization required',
  SignInRequired: 'Sign in required', AccessDenied: 'Access denied', RateLimited: 'Rate limited', Unavailable: 'Server unavailable',
  ClientSetupRequired: 'OAuth client setup required on this PC', AuthorizationFailed: 'Sign-in did not complete',
  AuthorizationPending: 'Waiting for browser authorization',
}
