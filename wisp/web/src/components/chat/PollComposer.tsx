import { useState } from 'react';
import type { ApiClient } from '../../api/api';
import type { PollDto } from '../../types';
import { Glyph } from '../ui/Icon';

interface Props {
  api: ApiClient;
  chatId: string | null;
  open?: boolean;
  onOpenChange?: (open: boolean) => void;
  onCreated: (poll: PollDto) => void;
  onError: (message: string) => void;
}

const QUESTION_LIMIT = 500;
const OPTION_LIMIT = 100;
const MAX_OPTIONS = 10;

export function PollComposer(props: Props) {
  const internal = useState(false);
  const open = props.open !== undefined ? props.open : internal[0];
  const setOpen = (value: boolean) => {
    internal[1](value);
    props.onOpenChange?.(value);
  };
  const { api, chatId, onCreated, onError } = props;
  const [question, setQuestion] = useState('');
  const [options, setOptions] = useState<string[]>(['', '']);
  const [busy, setBusy] = useState(false);

  const cleanOptions = options.map((option) => option.trim()).filter(Boolean);
  const uniqueOptions = new Set(cleanOptions.map((option) => option.toLowerCase()));
  const canCreate =
    !busy &&
    !!chatId &&
    !!question.trim() &&
    cleanOptions.length >= 2 &&
    uniqueOptions.size === cleanOptions.length;

  const setOption = (index: number, value: string) => {
    setOptions((items) => items.map((item, i) => (i === index ? value : item)));
  };

  const addOption = () => {
    setOptions((items) => (items.length < MAX_OPTIONS ? [...items, ''] : items));
  };

  const removeOption = (index: number) => {
    setOptions((items) => (items.length <= 2 ? items : items.filter((_, i) => i !== index)));
  };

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
      {props.open === undefined && (
        <button className={`wpf-composer-icon ${open ? 'selected' : ''}`} title="Create poll" disabled={!chatId} onClick={() => setOpen(!open)}>
          <Glyph code={'\uE90A'} size={16} />
        </button>
      )}
      {open && (
        <div className="wpf-poll-composer pollc-root">
          <div className="pollc-header">
            <span className="pollc-title">New poll</span>
            <button className="wpf-ghost pollc-close" title="Close" disabled={busy} onClick={() => setOpen(false)}>
              <Glyph code={'\uE8BB'} size={13} />
            </button>
          </div>
          <label className="pollc-label" htmlFor="pollc-question">Question</label>
          <input
            id="pollc-question"
            className="wpf-field pollc-question"
            value={question}
            maxLength={QUESTION_LIMIT}
            placeholder="Question text"
            onChange={(e) => setQuestion(e.target.value)}
          />
          <div className="pollc-counter">{QUESTION_LIMIT - question.length} characters left</div>
          <div className="pollc-label pollc-label-options">Answer options</div>
          {options.map((option, index) => (
            <div className="pollc-option-row" key={index}>
              <input
                className="wpf-field pollc-option"
                value={option}
                maxLength={OPTION_LIMIT}
                placeholder={`Option ${index + 1}`}
                onChange={(e) => setOption(index, e.target.value)}
              />
              <button
                className="wpf-ghost pollc-remove"
                title="Remove option"
                disabled={options.length <= 2 || busy}
                onClick={() => removeOption(index)}
              >
                <Glyph code={'\uE8BB'} size={12} />
              </button>
            </div>
          ))}
          {options.length < MAX_OPTIONS && (
            <button className="wpf-ghost pollc-add" onClick={addOption} disabled={busy}>
              <Glyph code={'\uE710'} size={14} /> Add answer…
            </button>
          )}
          <div className="pollc-limit">
            {options.length >= MAX_OPTIONS
              ? 'Limit reached: 10 options'
              : `You can add ${MAX_OPTIONS - options.length} more answer options.`}
          </div>
          <div className="pollc-footer">
            <div className="pollc-note">Everyone can vote and change their vote until you finish the poll.</div>
            <div className="pollc-buttons">
              <button className="wpf-secondary" disabled={busy} onClick={() => setOpen(false)}>Cancel</button>
              <button className="wpf-primary" disabled={!canCreate} onClick={() => void create()}>Create</button>
            </div>
          </div>
        </div>
      )}
    </>
  );
}
