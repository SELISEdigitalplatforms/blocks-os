import type { AuthMode, BodyMode, RequestKind, TestKind } from "@/modules/logic/function-app/utils/playground/model";

/** Saved requests of the project (`/functionapp/playground/saved`), shared with the team. Never holds a token. */
export interface ISavedKeyValue {
  name: string;
  value: string;
  enabled: boolean;
}

export interface ISavedTest {
  kind: TestKind;
  path: string | null;
  value: string | null;
}

export interface ISavedExample {
  name: string;
  status: number;
  body: string;
  headers: ISavedKeyValue[];
  durationMs: number;
  savedAt?: string;
}

export interface ISavedRequestInput {
  name: string;
  folderId: string | null;
  kind: RequestKind;
  functionId: string | null;
  method: string;
  path: string;
  params: ISavedKeyValue[];
  headers: ISavedKeyValue[];
  bodyMode: BodyMode;
  body: string;
  formFields: ISavedKeyValue[];
  authMode: AuthMode;
  actionName: string | null;
  scheduleIndex: number | null;
  tests: ISavedTest[];
  settings: { timeoutMs: number; followRedirects: boolean };
}

export interface ISavedRequest extends ISavedRequestInput {
  id: string;
  version: number;
  examples: ISavedExample[];
  createdBy: string;
  createdAt: string;
  updatedBy: string;
  updatedAt: string;
}

export interface ISavedFolder {
  id: string;
  name: string;
  version: number;
  createdBy: string;
  createdAt: string;
  updatedAt: string;
}

export interface ISavedRequests {
  folders: ISavedFolder[];
  requests: ISavedRequest[];
}

/** Answer of "send an Action to one function" and "run schedule now". */
export interface IPlaygroundRunAnswer {
  requestId: string;
}
