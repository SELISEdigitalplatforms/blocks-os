/** A small in-memory Monaco for tests: models by address, editors, and nothing else. */
export interface IFakeUri {
  scheme: string;
  path: string;
  toString: () => string;
}

export const parseUri = (text: string): IFakeUri => {
  const match = /^(\w+):\/\/(.*)$/.exec(text);
  const scheme = match?.[1] ?? "file";
  return { scheme, path: match?.[2] ?? text, toString: () => text };
};

export const makeFakeMonaco = () => {
  const models = new Map<string, ReturnType<typeof makeModel>>();
  const editors: { getModel: () => unknown; getRawOptions: () => { readOnly?: boolean } }[] = [];

  const makeModel = (text: string, language: string, uri: IFakeUri) => {
    let value = text;
    let disposed = false;
    const listeners: (() => void)[] = [];
    const model = {
      uri,
      language,
      isDisposed: () => disposed,
      dispose: () => {
        disposed = true;
        models.delete(uri.toString());
      },
      getValue: () => value,
      setValue: (next: string) => {
        value = next;
        listeners.forEach((listener) => listener());
      },
      /** What an applied workspace edit does: a change that is not a `setValue`. */
      edit: (next: string) => model.setValue(next),
      onDidChangeContent: (listener: () => void) => {
        listeners.push(listener);
        return { dispose: () => listeners.splice(listeners.indexOf(listener), 1) };
      },
    };
    return model;
  };

  const monaco = {
    Uri: { parse: parseUri },
    editor: {
      getModel: (uri: IFakeUri) => models.get(uri.toString()) ?? null,
      createModel: (text: string, language: string, uri: IFakeUri) => {
        const model = makeModel(text, language, uri);
        models.set(uri.toString(), model);
        return model;
      },
      getEditors: () => editors,
    },
  };
  return { monaco, models, editors };
};
