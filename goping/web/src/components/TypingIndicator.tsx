/** "typing" + three bouncing dots — the release typing indicator. */
export function TypingIndicator() {
  return (
    <span className="typing-indicator">
      <span className="typing-label">typing</span>
      <span className="typing-dots" aria-hidden="true"><i /><i /><i /></span>
    </span>
  );
}
