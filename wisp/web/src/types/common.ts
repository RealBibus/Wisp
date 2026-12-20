export interface LimitsDto {
  maxTextLength: number;
  maxVoiceSeconds: number;
  maxCallMinutes: number;
  maxFileBytes: number;
}

export interface ClientConfigDto {
  allowDeleteOthersMessages: boolean;
  limits: LimitsDto;
  /** Global service toggles (service name -> enabled); clients can hide/disable UI. */
  serviceToggles?: Record<string, boolean>;
}

export interface AdminTokenDto {
  id: string;
  label?: string | null;
  createdAt?: string;
  lastUsedAt?: string | null;
  revokedAt?: string | null;
}

export interface ServiceToggleDto {
  service: string;
  enabled: boolean;
}

export interface AdminUserDto {
  id: string;
  username: string;
  nickname?: string | null;
  isAdmin: boolean;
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
