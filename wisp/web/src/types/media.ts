export interface VoicePayload {
  path?: string;
  url?: string;
  durationSec?: number;
}

export interface MediaPayload {
  url?: string;
  path?: string;
  fileName?: string;
  filename?: string;
  sizeBytes?: number;
  size?: number;
  mime?: string;
  contentType?: string;
  media?: MediaPayload;
  payload?: MediaPayload;
}
