import { useState } from 'react';
import type { ApiClient } from '../api';
import type { PollDto } from '../types';
import { Glyph } from './Icon';

interface Props {
  api: ApiClient;
  chatId: string | null;
  onCreated: (poll: PollDto) => void;
  onError: (message: string) => void;
}

export function PollComposer({ api, chatId, onCreated, onError }: Props) {
  const [open, setOpen] = useState(false);
  const [question, setQuestion] = useState('');
  const [options, setOptions] = useState(['', '']);
  const [busy, setBusy] = useState(false);

  const create = async () => {
    if (!chatId) return;
    const clean = options.map((option) => option.trim()).filter(Boolean);
    if (!question.trim() || clean.length < 2) {
      onError('Enter a question and at least two options.');
      return;
    }
    setBusy(true);
    try {
      const poll = await api.createPoll(chatId, question.trim(), clean);
      onCreated(poll);
      setQuestion('');
      setOptions(['', '']);
      setOpen(false);
    } catch (error) {
      onError(error instanceof Error ? error.message : String(error));
    } finally {
      setBusy(false);
    }
  };

  return (
    <>
      <button className={`wpf-composer-icon ${open ? 'selected' : ''}`} title="Create poll" disabled={!chatId} onClick={() => setOpen((value) => !value)}>
        <Glyph code="\uE90A" size={16} />
      </button>
      {open && (
        <div className="wpf-poll-composer">
          <div className="wpf-poll-label">Question</div>
          <input className="wpf-field" value={question} onChange={(e) => setQuestion(e.target.value)} maxLength={500} />
          <div className="wpf-poll-label">Options</div>
          <textarea
            className="wpf-field wpf-poll-options"
            value={options.join('\n')}
            onChange={(e) => setOptions(e.target.value.split('\n'))}
            title="One option per line"
          />
          <div className="wpf-poll-actions">
            <button className="wpf-primary" disabled={busy} onClick={() => void create()}>Create poll</button>
            <button className="wpf-secondary" onClick={() => setOpen(false)}>Cancel</button>
          </div>
        </div>
      )}
    </>
  );
}
