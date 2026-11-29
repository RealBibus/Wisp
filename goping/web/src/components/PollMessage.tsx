import { useEffect, useState } from 'react';
import type { ApiClient } from '../api';
import type { MessageDto, PollDto, PollPayload } from '../types';
import { parsePoll } from '../utils';
import { Icon } from './Icon';

interface Props {
  api: ApiClient;
  message: MessageDto;
  pollOverride?: PollDto;
  onVoted: (poll: PollDto) => void;
}

export function PollMessage({ api, message, pollOverride, onVoted }: Props) {
  const [poll, setPoll] = useState<PollPayload | null>(() => parsePoll(message));
  const [error, setError] = useState('');

  useEffect(() => {
    if (pollOverride) {
      setPoll({
        pollId: pollOverride.id,
        id: pollOverride.id,
        question: pollOverride.question,
        text: pollOverride.question,
        options: pollOverride.options,
        totalVotes: pollOverride.totalVotes,
        myVoteOptionId: pollOverride.myVoteOptionId,
      } as PollPayload);
    } else {
      setPoll(parsePoll(message));
    }
  }, [pollOverride, message.text]);

  if (!poll) return <span className="plain-text">{message.text}</span>;

  const vote = async (option: string | { id: string; text: string }) => {
    const optionId = typeof option === 'string' ? option : option.id;
    setError('');
    try {
      const updated = await api.votePoll(message.chatId, poll.pollId || poll.id || '', optionId);
      onVoted(updated);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  const total = Number((poll as any).totalVotes) || 0;
  const mine = (poll as any).myVoteOptionId as string | null | undefined;

  return (
    <div className="poll-message">
      <div className="poll-question"><Icon name="poll" size={14} /> {poll.question || poll.text}</div>
      {poll.options?.map((option) => {
        const id = typeof option === 'string' ? option : option.id;
        const label = typeof option === 'string' ? option : option.text;
        const votes = typeof option === 'string' ? 0 : Number(option.votes || 0);
        const percent = total > 0 ? Math.round((votes / total) * 100) : 0;
        return (
          <button
            key={id}
            className={`poll-option ${mine === id ? 'voted' : ''}`}
            onClick={() => void vote(option)}
          >
            <span className="poll-fill" style={{ width: `${percent}%` }} />
            <span className="poll-label">{label}</span>
            {total > 0 && <small>{votes} · {percent}%</small>}
          </button>
        );
      })}
      {total > 0 && <div className="poll-total">{total} vote{total === 1 ? '' : 's'}</div>}
      {error && <div className="error-box">{error}</div>}
    </div>
  );
}
