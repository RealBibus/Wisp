export interface PollOption {
  id: string;
  text: string;
  votes?: number;
  voters?: string[];
}

export interface PollDto {
  id: string;
  question: string;
  options: PollOption[];
  totalVotes?: number;
  closed?: boolean;
  votedOptionIdSet?: boolean;
  myVoteOptionId?: string | null;
}

export interface PollPayload {
  pollId?: string;
  id?: string;
  question?: string;
  text?: string;
  options?: Array<string | PollOption>;
  poll?: PollPayload;
  payload?: PollPayload;
}
