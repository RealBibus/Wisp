export interface LimitsDto {
  maxTextLength: number;
  maxVoiceSeconds: number;
  maxCallMinutes: number;
  maxFileBytes: number;
}

export interface ClientConfigDto {
  allowDeleteOthersMessages: boolean;
  limits: LimitsDto;
}

export interface AdminTokenDto {
  id: string;
  label?: string | null;
  createdAt?: string;
  lastUsedAt?: string | null;
  revokedAt?: string | null;
}

export interface WsEvent {
  type: string;
  [key: string]: any;
}

export interface ApiErrorBody {
  code?: string;
  message?: string;
  details?: unknown;
  requestId?: string;
}
