import { projectText } from "@/layouts/project-overview/project-text";
import {
  ArrowRightLeft,
  Crown,
  FolderGit2,
  Package,
  Pencil,
  PowerOff,
  Server,
  Trash2,
  UserMinus,
  Users,
  Wrench,
} from "lucide-react";
import type { CommandDef } from "@/pages/console/palette";
import {
  DeactivateEnvironmentConfirm,
  EnvironmentPicker,
  RepairEnvironmentConfirm,
} from "./flows/environment-flows";
import {
  RemoveAccessConfirm,
  RemoveAccessPicker,
  TransferOwnershipConfirm,
  TransferOwnershipPicker,
} from "./flows/people-flows";
import { DeleteRepositoryConfirm, RepositoryPicker } from "./flows/repository-flows";
export const PROJECT_COMMANDS: CommandDef[] = [
  {
    id: "goto-project-overview",
    layer: "project",
    group: "Go to",
    get name() {
      return projectText("UI_VIEW_PROJECT_OVERVIEW");
    },
    get desc() {
      return projectText("UI_ENVIRONMENTS_PEOPLE_AND_SETTINGS_FOR_THE_CURRENT_PROJECT");
    },
    icon: Package,
    needs: "project",
    crossLayerOnly: true,
    keywords: ["project", "overview", "up", "out", "go to"],
    shortcut: { mod: true, shift: true, key: "j" },
    kind: "navigate",
    view: true,
    path: (id) => `/app/project/${id}/environments`,
  },
  {
    id: "new-environment",
    layer: "project",
    group: "Environments",
    get name() {
      return projectText("UI_NEW_ENVIRONMENT");
    },
    get desc() {
      return projectText("UI_ADD_AN_ENVIRONMENT_TO_THIS_PROJECT");
    },
    icon: Server,
    needs: "project",
    ownerOnly: true,
    keywords: ["stage", "prod", "dev"],
    kind: "navigate",
    path: (id) => `/app/project/${id}/environments?newEnv=true`,
  },
  {
    id: "start-migration",
    layer: "project",
    group: "Environments",
    get name() {
      return projectText("UI_START_MIGRATION");
    },
    get desc() {
      return projectText("UI_COPY_DATA_FROM_ONE_ENVIRONMENT_INTO_ANOTHER");
    },
    icon: ArrowRightLeft,
    needs: "project",
    grant: ["environments", "migrate"],
    keywords: ["move", "copy", "data", "transfer", "clone"],
    kind: "navigate",
    // The wizard lives on the console layer, outside the project routes, and re-checks the
    // same grant on arrival.
    path: () => "/app/data-migration",
  },
  {
    id: "repair-environment",
    layer: "project",
    group: "Environments",
    get name() {
      return projectText("UI_REPAIR_ENVIRONMENT");
    },
    get desc() {
      return projectText("UI_RE_RUN_SETUP_FOR_AN_ENVIRONMENT_THAT_DID_NOT_FINISH_PROVISIONING");
    },
    icon: Wrench,
    needs: "project",
    // Restore re-runs the whole provisioning routine and is owner-only server side.
    ownerOnly: true,
    keywords: ["restore", "fix", "setup", "provision", "stuck", "pending"],
    kind: "pick",
    get pickTitle() {
      return projectText("UI_REPAIR_WHICH_ENVIRONMENT");
    },
    Picker: EnvironmentPicker,
    Confirm: RepairEnvironmentConfirm,
  },
  {
    id: "deactivate-environment",
    layer: "project",
    group: "Environments",
    get name() {
      return projectText("UI_DEACTIVATE_ENVIRONMENT");
    },
    get desc() {
      return projectText("UI_TAKE_AN_ENVIRONMENT_OFFLINE");
    },
    icon: PowerOff,
    needs: "project",
    ownerOnly: true,
    destructive: true,
    keywords: ["disable", "shut down", "offline", "suspend", "stop"],
    kind: "pick",
    get pickTitle() {
      return projectText("UI_DEACTIVATE_WHICH_ENVIRONMENT");
    },
    Picker: EnvironmentPicker,
    Confirm: DeactivateEnvironmentConfirm,
  },
  {
    id: "invite-people",
    layer: "project",
    group: "People",
    get name() {
      return projectText("UI_INVITE_PEOPLE");
    },
    get desc() {
      return projectText("UI_INVITE_SOMEONE_TO_THIS_PROJECT");
    },
    icon: Users,
    needs: "project",
    grant: ["people", "invite"],
    keywords: ["member", "teammate"],
    kind: "navigate",
    path: (id) => `/app/project/${id}/people?invite=true`,
  },
  {
    id: "remove-access",
    layer: "project",
    group: "People",
    get name() {
      return projectText("UI_REMOVE_ACCESS_81");
    },
    get desc() {
      return projectText("UI_REVOKE_A_MEMBER_FROM_THIS_PROJECT");
    },
    icon: UserMinus,
    needs: "project",
    grant: ["people", "remove"],
    destructive: true,
    keywords: ["revoke", "kick", "remove person", "offboard"],
    kind: "pick",
    get pickTitle() {
      return projectText("UI_REMOVE_WHOSE_ACCESS");
    },
    Picker: RemoveAccessPicker,
    Confirm: RemoveAccessConfirm,
  },
  {
    id: "transfer-ownership",
    layer: "project",
    group: "People",
    get name() {
      return projectText("UI_TRANSFER_OWNERSHIP_84");
    },
    get desc() {
      return projectText("UI_HAND_THIS_PROJECT_TO_ANOTHER_MEMBER");
    },
    icon: Crown,
    needs: "project",
    ownerOnly: true,
    destructive: true,
    keywords: ["owner", "handover", "give", "reassign"],
    kind: "pick",
    get pickTitle() {
      return projectText("UI_TRANSFER_OWNERSHIP_TO_WHOM");
    },
    Picker: TransferOwnershipPicker,
    Confirm: TransferOwnershipConfirm,
  },
  {
    id: "add-repository",
    layer: "project",
    group: "Repositories",
    get name() {
      return projectText("UI_ADD_REPOSITORY");
    },
    get desc() {
      return projectText("UI_CONNECT_A_REPOSITORY_TO_THIS_PROJECT");
    },
    icon: FolderGit2,
    needs: "project",
    grant: ["repositories", "add"],
    keywords: ["git", "github", "repo"],
    kind: "navigate",
    path: (id) => `/app/project/${id}/repositories?addRepo=true`,
  },
  {
    id: "delete-repository",
    layer: "project",
    group: "Repositories",
    get name() {
      return projectText("UI_DELETE_REPOSITORY");
    },
    get desc() {
      return projectText("UI_DISCONNECT_A_REPOSITORY_AND_TEAR_DOWN_ITS_DEPLOYMENTS");
    },
    icon: Trash2,
    needs: "project",
    grant: ["repositories", "delete"],
    destructive: true,
    keywords: ["remove repo", "disconnect", "git"],
    kind: "pick",
    get pickTitle() {
      return projectText("UI_DELETE_WHICH_REPOSITORY");
    },
    Picker: RepositoryPicker,
    Confirm: DeleteRepositoryConfirm,
  },
  {
    id: "edit-project",
    layer: "project",
    group: "Project Settings",
    get name() {
      return projectText("UI_EDIT_PROJECT");
    },
    get desc() {
      return projectText("UI_RENAME_THIS_PROJECT");
    },
    icon: Pencil,
    needs: "project",
    grant: ["settings", "rename"],
    keywords: ["rename", "settings"],
    kind: "navigate",
    path: (id) => `/app/project/${id}/settings?editProject=true`,
  },
];
