// Migration: IAM User node (iamUser v2) parameters, from the old flat keys to the single `payload` key.
// Run with run.sh next to this file (README.md: steps, settings, undo).
//
// WHY. Up to main 4a8868f5 the node saved one key per field (organizationId, userId, email, firstName, lastName,
// userName, phoneNumber, language, roles, sendActivationMail, notifyUser, reason, searchName, searchEmail,
// accountStates, filterRoles, page, pageSize, roleMode) and the server built IAM's request from them. From dev
// 37aee96f the node saves only `payload`: IAM's own request for the operation as JSON template text, which the server
// fills in per item and sends as it is. The new server ignores the old keys, so an old node runs with an empty
// request (`{}`) and every item fails at IAM. This script writes each old node's `payload` from its old keys.
//
// DUAL-COMPATIBLE, SO RUN IT BEFORE THE DEPLOY. Nothing is removed: the old keys stay and `payload` is added next to
// them. The old server ignores `payload` and the new one ignores the old keys (unknown keys are ignored when parameters
// are read), so a migrated node runs the same on either build, and rolling back the deploy needs no data change.
//
// WHAT `payload` HOLDS: exactly the text the new editor builds for the operation (buildJsonFieldsPayload over
// iamUserRows, client node-schema-action-iamUser-v2.ts): every row in display order, two-space indented, text as JSON
// strings, a list / switch / number in fx mode as its bare {{ ... }} token. Values are mapped as the old server
// resolved them (ActionIamUserV2Node.cs on main):
//
//   operation       payload (new key <- old key)
//   getUsers        filter.name <- searchName, filter.email <- searchEmail, filter.accountStates <- accountStates,
//                   filter.roles <- filterRoles, filter.organizationIds <- [organizationId] (or [] when blank),
//                   page, pageSize, sort { property: "CreatedDate", isDescending: true } (the old fixed sort)
//   getUser         userId, organizationId
//   createUser      organizationId, email, firstName, lastName, userName, phoneNumber, language, roles,
//                   permissions <- [] (the old node always sent none), sendMail <- sendActivationMail, notifyUser
//   updateUser      itemId <- userId, organizationId, firstName, lastName, phoneNumber, language
//   activateUser    userId, reason
//   deactivateUser  userId
//   assignRoles     userId, organizationId, roles, permissions <- [], notifyUser   (see "Assign Roles" below)
//   revokeAccess    userId, organizationId, notifyUser
//
//   Text: as saved (a whitespace-only value is blank). Both builds fill {{ ... }} as text, trim it, and leave a blank
//   value out of the request.
//   List: a JSON array -> its entries as text, trimmed, blanks and repeats dropped (as the old server did); one whole
//   {{ ... }} expression -> that bare token (filled in as a typed value, as before); JSON text of a list (the old
//   editor's fx text, e.g. ["a", "{{ $json.b }}"]) -> that list; null / blank -> [].
//   Switch: true / false; "true" / "false" text in any case; one whole expression -> bare token; null / blank -> true.
//   Number (page, pageSize): a whole number or whole-number text; one whole expression -> bare token; null / blank ->
//   0 / 10.
//   A value the old server already refused (a list that is not a list, "yes" as a switch, ...) is written the way the
//   editor writes it (a JSON string, which IAM refuses too) and reported with a warning.
//
// ASSIGN ROLES. Old: roleMode "add" (the DEFAULT) read the user's roles and wrote the union; "replace" wrote exactly
// the selected roles. New: always replaces (IAM's users/access). A migrated "add" node would REMOVE every role that is
// not in its list. So by default an Assign Roles node that is not "replace" (add, missing, an expression, anything
// else) is NOT migrated: it is reported as "review", and after the deploy it fails loudly at IAM instead of silently
// removing roles. Fix those by hand (or set ASSIGN_ROLES_ADD=replace once you have checked they may replace).
//
// OUTPUTS CHANGED TOO (not fixable here). The old node emitted its own items (Get Users: one item per user with
// _page / _totalCount; mutations: { operation, status, userId, organizationId, httpStatus }). The new one emits IAM's
// response as it is (Get Users: one item, the users in `data`). Every line names the nodes that read this node's
// output (direct next nodes, and $node["<name>"] references anywhere): check their expressions.
//
// RE-RUNS. The script is idempotent. Next to `payload` it writes `payloadMigratedHash` (sha256 of the payload it
// wrote, 16 hex). On a later run a node is:
//   migrate     no payload yet: written.
//   up-to-date  its payload is what this script builds now: nothing to do.
//   refresh     its payload is still the one this script wrote, but the old keys changed since (someone edited the
//               node in the OLD editor after the first run): rewritten.
//   edited      its payload differs from what this script wrote (saved by the NEW editor): left as it is.
// So: run once before the deploy, and once more right after it (catches edits made in between).
//
// WHERE. The root database and every tenant database listed in <ROOT_DB>.Tenants, disabled tenants included (a tenant
// turned on again later must not come back with broken nodes). Each tenant database is opened through the tenant's
// OWN DbConnectionString, so tenants on another server than the root's are done too; only the main connection string
// is given. In each database: Workflows.Nodes (the draft), WorkflowVersions.Snapshot.Nodes (every version; the
// published one is what production runs) and WorkflowExecutions.WorkflowSnapshot.Nodes of the runs that are not
// Completed (Status 4): a waiting run, or a failed one resumed later, runs from its snapshot; a completed one never
// runs again. Only nodes with Type "iamUser" and Version "v2" are touched, and only their Parameters.payload and
// Parameters.payloadMigratedHash. Each write is guarded by the node's id, type and current payload at that array
// index, so a node saved meanwhile is not overwritten (reported as "conflict"; run again). A database is tried twice
// (a tenant server can time out); what still fails is listed with a ready-made ONLY_TENANTS line.
//
// BACKUP AND UNDO. Before a node is written, its old payload and hash (or that it had none) are saved in
// IamUserPayloadMigration_backup in the SAME database, one entry per node (a re-run keeps the first saved value, and
// records what it wrote last). REVERSE=true puts them back, only on a node whose payload is still the one this script
// wrote (a node saved since in the new editor is left alone and reported), and removes the entry it restored.
// DROP_BACKUP=true drops the backup collections once all is good.
//
// Settings (environment only; no connection string on a command line or in a file; run.sh sets them):
//   ROOT_MONGO_URI    connection string of the MAIN server (the one holding the root database)
//   ROOT_DB           name of the root database (its Tenants collection lists the tenants)
//   APPLY=true        write (default: dry run, which only prints what it would do)
//   EXPECTED_DB       must equal ROOT_DB for a write; when set it is checked in a dry run too
//   EXPECTED_HOST     must be one of the hosts of ROOT_MONGO_URI (with or without the port) for a write
//   REVERSE=true      undo from the backups (dry run unless APPLY=true)
//   DROP_BACKUP=true  drop the backup collections (dry run unless APPLY=true)
//   ONLY_TENANTS      optional, comma separated TenantIds: only these tenants (the root database is then left out
//                     unless it is listed)
//   SKIP_TENANTS      optional, comma separated TenantIds to leave out
//   SKIP_EXECUTIONS   optional, true: leave WorkflowExecutions out
//   ASSIGN_ROLES_ADD  optional, "skip" (default) or "replace": what to do with an Assign Roles node that is not "replace"
//   VERBOSE           optional, true: a line for every database, also those with nothing to do
//
//   mongosh --nodb --quiet --file iam-user-v2-payload.js
//
// Output: one JSON line per IAM User node in Workflows and WorkflowVersions ({db, collection, docId, workflowId,
// workflowName, nodeId, nodeName, operation, action, warnings?, readers?}); for WorkflowExecutions only the lines that
// need attention (review, warnings, conflict, skipped, edited). A line per database that has IAM User nodes, then a
// totals line. Values of the parameters and connection strings are never printed (per server only its host). Exit 1
// when a database failed or a write conflicted, else 0.
'use strict';

const crypto = require('crypto');

const NODE_TYPE = 'iamUser';
const NODE_VERSION = 'v2';
const PAYLOAD = 'payload';
const HASH = 'payloadMigratedHash';

// IamUserOperation, in its index order (the server also reads the index).
const OPERATIONS = ['getUsers', 'getUser', 'createUser', 'updateUser', 'activateUser', 'deactivateUser', 'assignRoles', 'revokeAccess'];


// ---- The new editor's rows (iamUserRows on dev): key, kind, default; groups nest. Order is display order. ----

const textRow = (key, defaultValue = '') => ({ key, kind: 'text', defaultValue });
const listRow = (key) => ({ key, kind: 'list', defaultValue: [] });
const boolRow = (key) => ({ key, kind: 'bool', defaultValue: true });
const intRow = (key, defaultValue) => ({ key, kind: 'int', defaultValue });

const ROWS = {
  createUser: [
    textRow('organizationId'), textRow('email'), textRow('firstName'), textRow('lastName'), textRow('userName'),
    textRow('phoneNumber'), textRow('language'), listRow('roles'), listRow('permissions'), boolRow('sendMail'), boolRow('notifyUser'),
  ],
  updateUser: [textRow('itemId'), textRow('organizationId'), textRow('firstName'), textRow('lastName'), textRow('phoneNumber'), textRow('language')],
  activateUser: [textRow('userId'), textRow('reason')],
  deactivateUser: [textRow('userId')],
  getUser: [textRow('userId'), textRow('organizationId')],
  assignRoles: [textRow('userId'), textRow('organizationId'), listRow('roles'), listRow('permissions'), boolRow('notifyUser')],
  revokeAccess: [textRow('userId'), textRow('organizationId'), boolRow('notifyUser')],
  getUsers: [
    { group: 'filter', rows: [textRow('name'), textRow('email'), listRow('accountStates'), listRow('roles'), listRow('organizationIds')] },
    intRow('page', 0),
    intRow('pageSize', 10),
    { group: 'sort', rows: [textRow('property', 'CreatedDate'), boolRow('isDescending')] },
  ],
};

// ---- buildJsonFieldsPayload (client json-fields-payload.ts), ported as it is ----

const WHOLE_EXPRESSION = /^\{\{[^{}]+\}\}$/;
const isFieldGroup = (item) => !!item && 'group' in item && Array.isArray(item.rows);
const isPlainObject = (value) => !!value && typeof value === 'object' && !Array.isArray(value);

function rowValueText(row, value, indent) {
  const shown = value === undefined || value === null ? row.defaultValue : value;
  if (row.kind === 'text' || row.kind === 'enum') {
    return JSON.stringify(typeof shown === 'string' ? shown : String(shown === undefined || shown === null ? '' : shown));
  }
  if (typeof shown === 'string') {
    const trimmed = shown.trim();
    return WHOLE_EXPRESSION.test(trimmed) ? trimmed : JSON.stringify(shown);
  }
  if (Array.isArray(shown)) {
    if (shown.length === 0) return '[]';
    const inner = indent + '  ';
    return '[\n' + shown.map((entry) => inner + JSON.stringify(String(entry))).join(',\n') + '\n' + indent + ']';
  }
  return JSON.stringify(shown);
}

function buildJsonFieldsPayload(items, values) {
  const line = (key, valueText, indent) => indent + JSON.stringify(key) + ': ' + valueText;
  const lines = items.map((item) => {
    if (!isFieldGroup(item)) return line(item.key, rowValueText(item, values[item.key], '  '), '  ');
    const groupValues = values[item.group];
    const inner = item.rows.map((row) =>
      line(row.key, rowValueText(row, isPlainObject(groupValues) ? groupValues[row.key] : undefined, '    '), '    '));
    return line(item.group, inner.length > 0 ? '{\n' + inner.join(',\n') + '\n  }' : '{}', '  ');
  });
  return lines.length > 0 ? '{\n' + lines.join(',\n') + '\n}' : '{}';
}

// ---- Old values, read the way the old server resolved them ----

/** A BSON number from mongosh (Long, Decimal128, Int32 wrappers) as a JS number; anything else as it is. */
function plain(value) {
  if (value && typeof value === 'object' && !Array.isArray(value)) {
    if (typeof value.toNumber === 'function') return value.toNumber();
    if (value._bsontype === 'Decimal128' || value._bsontype === 'Int32' || value._bsontype === 'Double') return Number(value.toString());
  }
  return value;
}

/**
 * JSON text in which a bare {{ ... }} token (outside a string) reads as that token's text, as the editor reads a saved
 * payload. { ok, value, bare }: bare is true when a bare token was found.
 */
function parseTemplate(text) {
  const token = /\{\{[^{}]+\}\}/y;
  let json = '';
  let inString = false;
  let bare = false;
  let i = 0;
  while (i < text.length) {
    const c = text[i];
    if (!inString && c === '{') {
      token.lastIndex = i;
      const match = token.exec(text);
      if (match) {
        json += JSON.stringify(match[0]);
        bare = true;
        i += match[0].length;
        continue;
      }
    }
    json += c;
    if (inString && c === '\\' && i + 1 < text.length) {
      json += text[i + 1];
      i += 2;
      continue;
    }
    if (c === '"') inString = !inString;
    i++;
  }
  try {
    return { ok: true, value: JSON.parse(json), bare };
  } catch (e) {
    return { ok: false, value: undefined, bare };
  }
}

/** Old `Text`: a string property; blank is "". A number or switch saved there is read as its text. */
function oldText(params, key, warn) {
  const raw = plain(params[key]);
  if (raw === undefined || raw === null) return '';
  if (typeof raw === 'string') return raw.trim() === '' ? '' : raw;
  if (typeof raw === 'number' || typeof raw === 'boolean') return String(raw);
  warn(key + ': not text (the old node could not read its parameters)');
  return JSON.stringify(raw);
}

function cleanList(array, key, warn) {
  const out = [];
  let bad = false;
  for (const entry of array.map(plain)) {
    if (typeof entry !== 'string' && typeof entry !== 'number') {
      bad = true;
      if (entry !== null && entry !== undefined) out.push(JSON.stringify(entry));
      continue;
    }
    const text = String(entry).trim();
    if (text.length > 0 && !out.includes(text)) out.push(text);
  }
  if (bad) warn(key + ': list holds entries that are not text (the old node failed every item)');
  return out;
}

/** Old list (JToken): an array, one whole expression, or JSON text of a list; null / blank is []. */
function oldList(params, key, warn) {
  const raw = plain(params[key]);
  if (raw === undefined || raw === null) return [];
  if (Array.isArray(raw)) return cleanList(raw, key, warn);
  if (typeof raw === 'string') {
    const text = raw.trim();
    if (text === '') return [];
    if (WHOLE_EXPRESSION.test(text)) return text;
    const parsed = parseTemplate(text);
    if (parsed.ok && parsed.value === null) return [];
    if (parsed.ok && Array.isArray(parsed.value)) {
      if (parsed.bare) warn(key + ': an unquoted {{ }} inside the list is now filled in as text');
      return cleanList(parsed.value, key, warn);
    }
  }
  warn(key + ': not a list (the old node failed every item); written as text, which IAM refuses');
  return typeof raw === 'string' ? raw : JSON.stringify(raw);
}

/** Old switch (JToken): true / false, "true" / "false" in any case, one whole expression; null / blank is true. */
function oldBool(params, key, warn) {
  const raw = plain(params[key]);
  if (raw === undefined || raw === null) return true;
  if (typeof raw === 'boolean') return raw;
  if (typeof raw === 'string') {
    const text = raw.trim();
    if (text === '') return true;
    if (WHOLE_EXPRESSION.test(text)) return text;
    if (/^(true|false)$/i.test(text)) return text.toLowerCase() === 'true';
    const parsed = parseTemplate(text);
    if (parsed.ok && parsed.value === null) return true;
    if (parsed.ok && typeof parsed.value === 'boolean' && !parsed.bare) return parsed.value;
    if (parsed.ok && typeof parsed.value === 'string' && !parsed.bare && /^\s*(true|false)\s*$/i.test(parsed.value)) {
      return parsed.value.trim().toLowerCase() === 'true';
    }
    warn(key + ': not true / false (the old node failed every item); written as text, which IAM refuses');
    return raw;
  }
  warn(key + ': not true / false (the old node failed every item)');
  return raw;
}

const INT_MIN = -2147483648;
const INT_MAX = 2147483647;
const wholeInt = (n) => typeof n === 'number' && Number.isInteger(n) && n >= INT_MIN && n <= INT_MAX;

/** Old number (JToken): a whole number or its text, one whole expression; null / blank is the default. */
function oldInt(params, key, defaultValue, warn) {
  const raw = plain(params[key]);
  if (raw === undefined || raw === null) return defaultValue;
  if (wholeInt(raw)) return raw;
  if (typeof raw === 'string') {
    const text = raw.trim();
    if (text === '') return defaultValue;
    if (WHOLE_EXPRESSION.test(text)) return text;
    if (/^[+-]?\d+$/.test(text) && wholeInt(Number(text))) return Number(text);
    const parsed = parseTemplate(text);
    if (parsed.ok && parsed.value === null) return defaultValue;
    if (parsed.ok && !parsed.bare && wholeInt(parsed.value)) return parsed.value;
    if (parsed.ok && !parsed.bare && typeof parsed.value === 'string' && /^\s*[+-]?\d+\s*$/.test(parsed.value)
      && wholeInt(Number(parsed.value.trim()))) {
      return Number(parsed.value.trim());
    }
    warn(key + ': not a whole number (the old node failed every item); written as text, which IAM refuses');
    return raw;
  }
  warn(key + ': not a whole number (the old node failed every item)');
  return raw;
}

/** The saved operation as its camelCase name (the server reads names in any case, and the index); null if unknown. */
function operationOf(params) {
  const raw = plain(params.operation);
  if (raw === undefined || raw === null) return 'getUsers'; // the C# default
  if (typeof raw === 'number') return Number.isInteger(raw) && raw >= 0 && raw < OPERATIONS.length ? OPERATIONS[raw] : null;
  if (typeof raw !== 'string') return null;
  const text = raw.trim();
  if (/^\d+$/.test(text)) return OPERATIONS[Number(text)] || null;
  return OPERATIONS.find((name) => name.toLowerCase() === text.toLowerCase()) || null;
}

/** Old roleMode: a string property, "add" when missing; resolved and trimmed, then exactly "add" or "replace". */
function roleModeOf(params) {
  const raw = plain(params.roleMode);
  if (raw === undefined || raw === null) return 'add';
  if (typeof raw !== 'string') return 'invalid';
  const text = raw.trim();
  if (text.includes('{{')) return 'expression';
  return text === 'add' || text === 'replace' ? text : 'invalid';
}

/** The payload values of an operation, from the old keys (see the table at the top). */
function payloadValues(operation, p, warn) {
  const t = (key) => oldText(p, key, warn);
  switch (operation) {
    case 'getUsers': {
      const organizationId = t('organizationId').trim();
      return {
        filter: {
          name: t('searchName'),
          email: t('searchEmail'),
          accountStates: oldList(p, 'accountStates', warn),
          roles: oldList(p, 'filterRoles', warn),
          organizationIds: organizationId === '' ? [] : [organizationId],
        },
        page: oldInt(p, 'page', 0, warn),
        pageSize: oldInt(p, 'pageSize', 10, warn),
        sort: { property: 'CreatedDate', isDescending: true },
      };
    }
    case 'getUser':
      return { userId: t('userId'), organizationId: t('organizationId') };
    case 'createUser':
      return {
        organizationId: t('organizationId'),
        email: t('email'),
        firstName: t('firstName'),
        lastName: t('lastName'),
        userName: t('userName'),
        phoneNumber: t('phoneNumber'),
        language: t('language'),
        roles: oldList(p, 'roles', warn),
        permissions: [],
        sendMail: oldBool(p, 'sendActivationMail', warn),
        notifyUser: oldBool(p, 'notifyUser', warn),
      };
    case 'updateUser':
      return {
        itemId: t('userId'),
        organizationId: t('organizationId'),
        firstName: t('firstName'),
        lastName: t('lastName'),
        phoneNumber: t('phoneNumber'),
        language: t('language'),
      };
    case 'activateUser':
      return { userId: t('userId'), reason: t('reason') };
    case 'deactivateUser':
      return { userId: t('userId') };
    case 'assignRoles':
      return {
        userId: t('userId'),
        organizationId: t('organizationId'),
        roles: oldList(p, 'roles', warn),
        permissions: [],
        notifyUser: oldBool(p, 'notifyUser', warn),
      };
    case 'revokeAccess':
      return { userId: t('userId'), organizationId: t('organizationId'), notifyUser: oldBool(p, 'notifyUser', warn) };
    default:
      throw new Error('unknown operation ' + operation);
  }
}

const hashOf = (text) => crypto.createHash('sha256').update(text, 'utf8').digest('hex').slice(0, 16);

/**
 * What to do with one node's parameters. { action, operation, payload?, hash?, warnings }.
 * action: migrate | refresh | up-to-date | edited | review | skipped.
 */
function planNode(params, options) {
  const warnings = [];
  const warn = (message) => warnings.push(message);
  if (!isPlainObject(params)) {
    return { action: 'skipped', operation: null, warnings: ['Parameters is not an object'] };
  }
  const operation = operationOf(params);
  if (operation === null) {
    return { action: 'skipped', operation: null, warnings: ['unknown operation (the node fails on either build)'] };
  }

  const payload = buildJsonFieldsPayload(ROWS[operation], payloadValues(operation, params, warn));
  const hash = hashOf(payload);
  const current = params[PAYLOAD];
  const hasPayload = typeof current === 'string' && current.trim() !== '';

  if (hasPayload && current === payload) return { action: 'up-to-date', operation, warnings };
  // Saved by the new editor: the old keys no longer matter, so neither do their warnings.
  if (hasPayload && params[HASH] !== hashOf(current)) return { action: 'edited', operation, warnings: [] };

  if (operation === 'assignRoles' && options.assignRolesAdd !== 'replace') {
    const mode = roleModeOf(params);
    if (mode !== 'replace') {
      warnings.push(mode === 'add'
        ? 'roleMode is "add": the new node REPLACES the roles; not migrated (ASSIGN_ROLES_ADD=replace to migrate as replace)'
        : 'roleMode is ' + (mode === 'expression' ? 'an expression' : 'not add / replace')
          + ': the new node always replaces the roles; not migrated');
      return { action: 'review', operation, warnings };
    }
  }

  return { action: hasPayload ? 'refresh' : 'migrate', operation, payload, hash, warnings };
}


// ---- Where the nodes are ----

const BACKUP = 'IamUserPayloadMigration_backup';
const COMPLETED = 4; // WorkflowExecutionStatus.Completed (stored as its number)
const WRITES = ['migrated', 'refreshed', 'restored', 'dropped-backup'];

// Per collection: the array path, what names the workflow in a report line, what else the search needs, and the
// fields read (never a whole execution: its node outputs can be large).
const TARGETS = [
  {
    collection: 'Workflows', nodes: 'Nodes', edges: 'Edges', report: true, extra: {},
    workflowId: (d) => d.ItemId || d._id, workflowName: (d) => d.Name,
    fields: { ItemId: 1, Name: 1, Nodes: 1, Edges: 1 },
  },
  {
    collection: 'WorkflowVersions', nodes: 'Snapshot.Nodes', edges: 'Snapshot.Edges', report: true, extra: {},
    workflowId: (d) => d.WorkflowId || (d.Snapshot && d.Snapshot.ItemId), workflowName: (d) => d.Snapshot && d.Snapshot.Name,
    fields: { WorkflowId: 1, 'Snapshot.ItemId': 1, 'Snapshot.Name': 1, 'Snapshot.Nodes': 1, 'Snapshot.Edges': 1 },
  },
  {
    collection: 'WorkflowExecutions', nodes: 'WorkflowSnapshot.Nodes', edges: null, report: false,
    extra: { Status: { $nin: [COMPLETED, 'Completed'] } },
    workflowId: (d) => d.WorkflowId, workflowName: (d) => d.WorkflowName || (d.WorkflowSnapshot && d.WorkflowSnapshot.Name),
    fields: { WorkflowId: 1, WorkflowName: 1, Status: 1, 'WorkflowSnapshot.Name': 1, 'WorkflowSnapshot.Nodes': 1 },
  },
];

// ---- Report helpers ----

const getPath = (doc, path) => path.split('.').reduce((cur, part) => (cur && typeof cur === 'object' ? cur[part] : undefined), doc);
const nodeIdKey = (node) => ('_id' in node ? '_id' : 'Id' in node ? 'Id' : 'id' in node ? 'id' : null);
const nodeIdOf = (node) => {
  const key = nodeIdKey(node);
  return key === null ? null : node[key];
};

function anyString(value, test) {
  if (typeof value === 'string') return test(value);
  if (Array.isArray(value)) return value.some((v) => anyString(v, test));
  if (value && typeof value === 'object') return Object.keys(value).some((k) => anyString(value[k], test));
  return false;
}

/** Names of the nodes that read this node's output: next nodes by edge, and $node["name"] references anywhere. */
function readersOf(node, nodes, edges) {
  const id = String(nodeIdOf(node));
  const name = node.Name;
  const byId = new Map(nodes.map((n) => [String(nodeIdOf(n)), n]));
  const readers = new Set();
  for (const edge of Array.isArray(edges) ? edges : []) {
    const source = edge && (edge.Source !== undefined ? edge.Source : edge.source);
    const target = edge && (edge.Target !== undefined ? edge.Target : edge.target);
    if (String(source) === id && byId.has(String(target))) readers.add(byId.get(String(target)).Name);
  }
  if (typeof name === 'string' && name.length > 0) {
    const refs = ['$node["' + name + '"]', "$node['" + name + "']"];
    for (const other of nodes) {
      if (other !== node && anyString(other.Parameters, (s) => refs.some((r) => s.includes(r)))) readers.add(other.Name);
    }
  }
  return [...readers].filter((n) => n !== undefined);
}

/** An error's first line, with any connection string in it replaced. */
const hide = (error) => String(error && error.message ? error.message : error).split('\n')[0].replace(/mongodb(\+srv)?:\/\/\S+/gi, '[uri]');

const count = (counts, key) => { counts[key] = (counts[key] || 0) + 1; };

// ---- Migrate ----

/** Saves a node's old payload and hash before it is written (the first value saved is kept), and what is written. */
function saveBackup(database, target, doc, node, plan) {
  const params = node.Parameters;
  const entry = {
    Collection: target.collection,
    DocId: doc._id,
    NodesPath: target.nodes,
    NodeIdKey: nodeIdKey(node),
    NodeId: nodeIdOf(node),
    HadPayload: PAYLOAD in params,
    Payload: PAYLOAD in params ? params[PAYLOAD] : null,
    HadHash: HASH in params,
    Hash: HASH in params ? params[HASH] : null,
    BackedUpAt: new Date(),
  };
  database.getCollection(BACKUP).updateOne(
    { _id: target.collection + '|' + String(doc._id) + '|' + String(nodeIdOf(node)) },
    { $setOnInsert: entry, $set: { Written: plan.payload, WrittenHash: plan.hash, WrittenAt: new Date() } },
    { upsert: true },
  );
}

function migrateCollection(database, dbName, target, run, counts) {
  const collection = database.getCollection(target.collection);
  const filter = Object.assign({}, target.extra);
  filter[target.nodes] = { $elemMatch: { Type: NODE_TYPE } };
  let docs = 0;

  for (const doc of collection.find(filter, target.fields).batchSize(100)) {
    docs++;
    const nodes = getPath(doc, target.nodes) || [];
    const edges = target.edges ? getPath(doc, target.edges) : null;
    nodes.forEach((node, index) => {
      if (!node || node.Type !== NODE_TYPE) return;
      const base = {
        db: dbName,
        collection: target.collection,
        docId: String(doc._id),
        workflowId: target.workflowId(doc) === undefined ? null : String(target.workflowId(doc)),
        workflowName: target.workflowName(doc) || null,
        nodeId: nodeIdOf(node) === null ? null : String(nodeIdOf(node)),
        nodeName: node.Name || null,
      };

      let plan;
      if (node.Version !== NODE_VERSION) {
        plan = { action: 'skipped', operation: null, warnings: ['Version is ' + JSON.stringify(node.Version) + ', not v2'] };
      } else if (nodeIdKey(node) === null) {
        plan = { action: 'skipped', operation: null, warnings: ['node has no id to guard the write with'] };
      } else {
        plan = planNode(node.Parameters, run);
      }

      if (run.apply && (plan.action === 'migrate' || plan.action === 'refresh')) {
        saveBackup(database, target, doc, node, plan);
        const at = target.nodes + '.' + index;
        const guard = { _id: doc._id };
        guard[at + '.' + nodeIdKey(node)] = nodeIdOf(node);
        guard[at + '.Type'] = NODE_TYPE;
        guard[at + '.Parameters.' + PAYLOAD] = node.Parameters[PAYLOAD] === undefined ? { $exists: false } : node.Parameters[PAYLOAD];
        const set = {};
        set[at + '.Parameters.' + PAYLOAD] = plan.payload;
        set[at + '.Parameters.' + HASH] = plan.hash;
        const result = collection.updateOne(guard, { $set: set });
        if (result.matchedCount !== 1) {
          plan = Object.assign({}, plan, { action: 'conflict', warnings: plan.warnings.concat(['changed while the script ran; run again']) });
        }
      }

      const done = { migrate: 'migrated', refresh: 'refreshed' };
      const action = done[plan.action] ? (run.apply ? done[plan.action] : 'would-' + plan.action) : plan.action;
      count(counts, action);
      if (plan.warnings.length > 0) count(counts, 'warnings');

      const attention = plan.warnings.length > 0 || ['review', 'conflict', 'skipped', 'edited'].includes(plan.action);
      if (target.report || attention) {
        const line = Object.assign({}, base, { operation: plan.operation, action });
        if (plan.warnings.length > 0) line.warnings = plan.warnings;
        if (target.report) {
          const readers = readersOf(node, nodes, edges);
          if (readers.length > 0) line.readers = readers;
        }
        print(JSON.stringify(line));
      }
    });
  }
  return docs;
}

/** One database: { counts, summary } (summary null when it holds nothing for this mode). */
function migrateDatabase(database, dbName, run) {
  const present = database.getCollectionNames();
  const counts = {};
  const parts = [];
  let found = 0;
  for (const target of TARGETS) {
    if (target.collection === 'WorkflowExecutions' && run.skipExecutions) continue;
    if (!present.includes(target.collection)) continue;
    const docs = migrateCollection(database, dbName, target, run, counts);
    found += docs;
    parts.push(target.collection + ' ' + docs);
  }
  return { counts, summary: found > 0 ? 'documents with an IAM User node: ' + parts.join(', ') : null };
}

// ---- Undo and drop backup ----

function undoDatabase(database, dbName, run) {
  const counts = {};
  if (!database.getCollectionNames().includes(BACKUP)) return { counts, summary: null };
  const backup = database.getCollection(BACKUP);
  let entries = 0;
  for (const b of backup.find().toArray()) {
    entries++;
    const line = { db: dbName, collection: b.Collection, docId: String(b.DocId), nodeId: String(b.NodeId) };
    const coll = database.getCollection(b.Collection);
    const fields = {};
    fields[b.NodesPath] = 1;
    const doc = coll.findOne({ _id: b.DocId }, fields);
    const nodes = (doc && getPath(doc, b.NodesPath)) || [];
    const node = nodes.find((n) => n && n.Type === NODE_TYPE && n[b.NodeIdKey] !== undefined && String(n[b.NodeIdKey]) === String(b.NodeId));
    const params = node && isPlainObject(node.Parameters) ? node.Parameters : null;

    let action;
    if (!params) {
      action = 'gone'; // the document or the node was deleted since: nothing to put back
      if (run.apply) backup.deleteOne({ _id: b._id });
    } else {
      const current = params[PAYLOAD];
      const before = b.HadPayload ? b.Payload : undefined;
      if (current === before && (HASH in params) === b.HadHash && (!b.HadHash || params[HASH] === b.Hash)) {
        action = 'already-restored';
        if (run.apply) backup.deleteOne({ _id: b._id });
      } else if (current !== b.Written) {
        action = 'changed-since'; // saved since (new editor, or someone else): left as it is, entry kept
      } else if (!run.apply) {
        action = 'would-restore';
      } else {
        const at = b.NodesPath + '.$[n].Parameters.';
        const set = {};
        const unset = {};
        if (b.HadPayload) set[at + PAYLOAD] = b.Payload; else unset[at + PAYLOAD] = '';
        if (b.HadHash) set[at + HASH] = b.Hash; else unset[at + HASH] = '';
        const update = {};
        if (Object.keys(set).length > 0) update.$set = set;
        if (Object.keys(unset).length > 0) update.$unset = unset;
        const match = { Type: NODE_TYPE };
        match[b.NodeIdKey] = b.NodeId;
        match['Parameters.' + PAYLOAD] = b.Written;
        const arrayFilter = {};
        for (const key of Object.keys(match)) arrayFilter['n.' + key] = match[key];
        const filter = { _id: b.DocId };
        filter[b.NodesPath] = { $elemMatch: match };
        const result = coll.updateOne(filter, update, { arrayFilters: [arrayFilter] });
        if (result.matchedCount === 1) {
          action = 'restored';
          backup.deleteOne({ _id: b._id });
        } else {
          action = 'conflict';
        }
      }
    }
    count(counts, action);
    line.action = action;
    if (action !== 'already-restored') print(JSON.stringify(line));
  }
  return { counts, summary: entries > 0 ? 'backup entries: ' + entries : null };
}

function dropBackupDatabase(database, dbName, run) {
  const counts = {};
  if (!database.getCollectionNames().includes(BACKUP)) return { counts, summary: null };
  const entries = database.getCollection(BACKUP).countDocuments({});
  if (run.apply) database.getCollection(BACKUP).drop();
  count(counts, run.apply ? 'dropped-backup' : 'would-drop-backup');
  return { counts, summary: (run.apply ? 'dropped ' : 'would drop ') + BACKUP + ' (' + entries + ' entries)' };
}

// ---- Settings and guards (as seed-tenant-permissions.js) ----

function list(name) {
  return (process.env[name] || '').split(',').map((s) => s.trim()).filter((s) => s.length > 0);
}

function settings() {
  if (!process.env.ROOT_MONGO_URI || !process.env.ROOT_DB) {
    throw new Error('set ROOT_MONGO_URI and ROOT_DB in the environment (run as: mongosh --nodb --file <script>)');
  }
  const assignRolesAdd = (process.env.ASSIGN_ROLES_ADD || 'skip').trim();
  if (assignRolesAdd !== 'skip' && assignRolesAdd !== 'replace') {
    throw new Error("ASSIGN_ROLES_ADD must be 'skip' or 'replace'");
  }
  const reverse = process.env.REVERSE === 'true';
  const dropBackup = process.env.DROP_BACKUP === 'true';
  if (reverse && dropBackup) throw new Error('REVERSE and DROP_BACKUP cannot both be set');
  return {
    name: process.env.ROOT_DB,
    apply: process.env.APPLY === 'true',
    rootUri: process.env.ROOT_MONGO_URI,
    expected: process.env.EXPECTED_DB,
    expectedHost: process.env.EXPECTED_HOST,
    skipExecutions: process.env.SKIP_EXECUTIONS === 'true',
    verbose: process.env.VERBOSE === 'true',
    mode: reverse ? 'undo' : dropBackup ? 'drop-backup' : 'migrate',
    assignRolesAdd,
  };
}

function guardWrites(run) {
  if (run.expected !== undefined && run.expected !== '' && run.expected !== run.name) {
    throw new Error("EXPECTED_DB is '" + run.expected + "' but ROOT_DB is '" + run.name + "'; refusing to run (wrong environment?)");
  }
  if (run.apply && !run.expected) {
    throw new Error('APPLY=true needs EXPECTED_DB=' + run.name + ' (the root database you mean to change)');
  }
  const set = run.expectedHost !== undefined && run.expectedHost !== '';
  if (set && !hostMatches(hostsOf(run.rootUri), run.expectedHost)) {
    throw new Error("EXPECTED_HOST '" + run.expectedHost + "' is none of the hosts of ROOT_MONGO_URI; refusing to run (wrong cluster?)");
  }
  if (run.apply && !set) {
    throw new Error('APPLY=true needs EXPECTED_HOST=<a host of ROOT_MONGO_URI> (the cluster you mean to change)');
  }
}

/** Hosts (host:port, lower case) of a MongoDB connection string; never the credentials. SRV hosts have no port. */
function hostsOf(uri) {
  if (typeof uri !== 'string') return [];
  const srv = uri.startsWith('mongodb+srv://');
  let rest = uri.replace(/^mongodb(\+srv)?:\/\//, '');
  rest = rest.split(/[/?]/)[0];
  rest = rest.slice(rest.lastIndexOf('@') + 1);
  return rest.split(',').filter((h) => h.length > 0).map((h) => {
    const host = h.toLowerCase();
    return srv || host.includes(':') ? host : host + ':27017';
  });
}

function hostMatches(hosts, expectedHost) {
  const h = expectedHost.trim().toLowerCase();
  return hosts.includes(h) || hosts.includes(h.includes(':') ? h : h + ':27017');
}

// ---- Run ----

function main() {
  try {
    const run = settings();
    guardWrites(run);
    const work = run.mode === 'undo' ? undoDatabase : run.mode === 'drop-backup' ? dropBackupDatabase : migrateDatabase;
    const mainConn = new Mongo(run.rootUri);
    const root = mainConn.getDB(run.name);
    if (!root.getCollectionNames().includes('Tenants')) {
      throw new Error(run.name + ' has no Tenants collection: is ROOT_MONGO_URI the main server and ROOT_DB the root database?');
    }
    const totals = {};
    const failed = [];
    let done = 0;
    print('iam-user-v2-payload: ' + run.mode + ', root database ' + run.name + ', ASSIGN_ROLES_ADD=' + run.assignRolesAdd
      + (run.skipExecutions ? ', executions skipped' : '')
      + (run.apply ? '' : ' (dry run: set APPLY=true, EXPECTED_DB and EXPECTED_HOST to write)'));

    // One database, tried twice. Writes of a failed first try did happen, so they count; the rest comes from the last try.
    const processDb = (conn, dbName, label) => {
      const attempts = [];
      let lastError = null;
      for (let attempt = 1; attempt <= 2; attempt++) {
        const counts = {};
        try {
          const result = work(conn.getDB(dbName), dbName, run);
          Object.assign(counts, result.counts);
          attempts.push(counts);
          lastError = null;
          if (result.summary || run.verbose) print('db ' + dbName + ' (' + label + '): ' + (result.summary || 'nothing to do'));
          break;
        } catch (error) {
          attempts.push(counts);
          lastError = error;
          if (attempt === 1) print('db ' + dbName + ' (' + label + '): ' + hide(error) + '; trying again');
        }
      }
      const merged = Object.assign({}, attempts[attempts.length - 1]);
      for (const key of WRITES) {
        const sum = attempts.reduce((n, c) => n + (c[key] || 0), 0);
        if (sum > 0) merged[key] = sum;
      }
      for (const [key, n] of Object.entries(merged)) totals[key] = (totals[key] || 0) + n;
      if (lastError) {
        failed.push(label);
        print('FAILED: ' + label + ' (' + dbName + '): ' + hide(lastError));
      } else {
        done++;
      }
      if ((done + failed.length) % 250 === 0) print('  ... ' + (done + failed.length) + ' database(s) done');
    };

    const only = list('ONLY_TENANTS');
    const skip = list('SKIP_TENANTS');
    const filter = only.length > 0 ? { TenantId: { $in: only } } : {};
    const groups = new Map(); // connection string -> Map(dbName -> label)
    let records = 0;
    let duplicates = 0;
    let rootListed = false;
    for (const t of root.getCollection('Tenants').find(filter, { TenantId: 1, DBName: 1, DbConnectionString: 1, IsRootTenant: 1 }).toArray()) {
      records++;
      const label = String(t.TenantId || t._id);
      if (skip.includes(label)) {
        print('tenant ' + label + ': skipped (SKIP_TENANTS)');
        continue;
      }
      const dbName = typeof t.DBName === 'string' ? t.DBName.trim() : '';
      const cs = typeof t.DbConnectionString === 'string' ? t.DbConnectionString.trim() : '';
      if (!dbName || !cs) {
        failed.push(label);
        print('FAILED: tenant ' + label + ' has no DBName or DbConnectionString');
        continue;
      }
      if (!groups.has(cs)) groups.set(cs, new Map());
      const dbs = groups.get(cs);
      if (dbs.has(dbName)) {
        duplicates++;
        continue;
      }
      if (dbName === run.name) rootListed = true;
      dbs.set(dbName, t.IsRootTenant === true || dbName === run.name ? 'root ' + label : label);
    }
    const databases = [...groups.values()].reduce((n, m) => n + m.size, 0);
    print('tenants: ' + records + ' record(s), ' + databases + ' database(s) on ' + groups.size + ' connection(s), '
      + duplicates + ' duplicate record(s) skipped');

    if (!rootListed && only.length === 0) processDb(mainConn, run.name, 'root');
    for (const [cs, dbs] of groups) {
      print('connection ' + hostsOf(cs).join(',') + ': ' + dbs.size + ' database(s)');
      let conn;
      try {
        conn = new Mongo(cs);
      } catch (error) {
        for (const [dbName, label] of dbs) {
          failed.push(label);
          print('FAILED: ' + label + ' (' + dbName + '): cannot connect: ' + hide(error));
        }
        continue;
      }
      for (const [dbName, label] of dbs) processDb(conn, dbName, label);
    }

    const order = run.mode === 'undo'
      ? ['restored', 'would-restore', 'already-restored', 'changed-since', 'gone', 'conflict']
      : run.mode === 'drop-backup'
        ? ['dropped-backup', 'would-drop-backup']
        : ['migrated', 'would-migrate', 'refreshed', 'would-refresh', 'up-to-date', 'edited', 'review', 'conflict', 'skipped', 'warnings'];
    print('totals: ' + done + ' database(s) done, ' + failed.length + ' failed; '
      + (run.mode === 'migrate' ? 'nodes: ' : run.mode === 'undo' ? 'backup entries: ' : 'databases: ')
      + order.map((k) => k + ' ' + (totals[k] || 0)).join(', ')
      + (run.apply ? '' : ' (dry run: nothing written)'));
    if (failed.length > 0) {
      const ids = [...new Set(failed.filter((f) => f !== 'root').map((f) => f.replace(/^root /, '')))];
      print(failed.length + ' failed. Run again (finished databases have nothing left to do), or only these:');
      if (ids.length > 0) print('  ONLY_TENANTS=' + ids.join(','));
    }
    if (failed.length > 0 || (totals.conflict || 0) > 0) quit(1);
  } catch (error) {
    print('ERROR: ' + hide(error));
    quit(1);
  }
}

if (typeof Mongo === 'function') {
  main();
} else if (typeof module !== 'undefined') {
  // Loaded by node: the pure parts only, nothing runs.
  module.exports = { ROWS, buildJsonFieldsPayload, payloadValues, planNode, readersOf, hashOf, operationOf, roleModeOf };
}
