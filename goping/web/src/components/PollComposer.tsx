import { useState } from 'react';
import type { ApiClient } from '../api';
import type { PollDto } from '../types';
import { Icon } from './Icon';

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
      <button className="composer-tool" title="Create poll" disabled={!chatId} onClick={() => setOpen(true)}>
        <Icon name="poll" size={18} />
      </button>
      {open && (
        <div className="modal-backdrop" onMouseDown={() => setOpen(false)}>
          <div className="poll-composer" onMouseDown={(e) => e.stopPropagation()}>
            <header>
              <b>New poll</b>
              <button onClick={() => setOpen(false)} aria-label="Close"><Icon name="close" size={16} /></button>
            </header>
            <label className="field">
              <span>Question</span>
              <input value={question} onChange={(e) => setQuestion(e.target.value)} maxLength={500} />
            </label>
            <div className="field">
              <span>Options</span>
              {options.map((option, index) => (
                <div className="row" key={index}>
                  <input
                    value={option}
                    placeholder={`Option ${index + 1}`}
                    maxLength={200}
                    onChange={(e) => setOptions((items) => items.map((item, i) => i === index ? e.target.value : item))}
                  />
                  {options.length > 2 && (
                    <button onClick={() => setOptions((items) => items.filter((_, i) => i !== index))}>✕</button>
                  )}
                </div>
              ))}
            </div>
            <div className="row spaced">
              <button
                disabled={options.length >= 10}
                onClick={() => setOptions((items) => [...items, ''])}
              >
                <Icon name="plus" size={15} /> Option
              </button>
              <button className="primary" disabled={busy} onClick={() => void create()}>Create poll</button>
            </div>
          </div>
        </div>
      )}
    </>
  );
}
