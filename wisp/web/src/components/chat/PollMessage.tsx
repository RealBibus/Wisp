import { useEffect, useState } from 'react';
import type { ApiClient } from '../../api/api';
import type { MessageDto, PollDto, PollPayload } from '../../types';
import { parsePoll } from '../../utils/utils';
import { Icon } from '../ui/Icon';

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
        closed: pollOverride.closed,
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

  const pollId = poll.pollId || poll.id || '';
  const total = Number((poll as { totalVotes?: number }).totalVotes) || 0;
  const mine = (poll as { myVoteOptionId?: string | null }).myVoteOptionId;
  const closed = Boolean((poll as { closed?: boolean }).closed);

  return (
    <div className="poll-message">
      <div className="poll-question"><Icon name="poll" size={14} /> {poll.question || poll.text}</div>
      {poll.options?.map((option) => {
        const id = typeof option === 'string' ? option : option.id;
        const label = typeof option === 'string' ? option : option.text;
        const votes = typeof option === 'string' ? 0 : Number(option.votes || 0);
        const voters = typeof option === 'string' ? [] : option.voters || [];
        const percent = total > 0 ? Math.max(0, Math.min(100, Math.round((votes / total) * 100))) : 0;
        return (
          <button
            key={id}
            className={`poll-option ${mine === id ? 'voted' : ''}`}
            disabled={closed}
            onClick={() => void vote(option)}
          >
            <span className="poll-fill" style={{ width: `${percent}%` }} />
            <span className="poll-inner">
              <span className="poll-label">{label}</span>
              {voters.length > 0 && <span className="poll-voters">{voters.join(', ')}</span>}
            </span>
            <span className="poll-right">
              {mine === id && <span className="poll-check">✓</span>}
              {total > 0 && <span className="poll-percent">{percent}%</span>}
            </span>
          </button>
        );
      })}
      <div className="poll-footer">
        <span>{total === 0 ? 'No votes yet' : `${total} vote${total === 1 ? '' : 's'}`}{closed ? ' · Final results' : ' · Tap to vote'}</span>
        {closed && <span className="poll-ended">Ended</span>}
      </div>
      {error && <div className="error-box">{error}</div>}
    </div>
  );
}
