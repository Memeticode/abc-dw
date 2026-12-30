import { useQuery } from "@tanstack/react-query";
import { useState, type CSSProperties, type ReactNode } from "react";
import { NavLink, useLocation, useMatch, useNavigate } from "react-router";
import {
  connectionKeys,
  getConnectionState,
  listConnections,
  productNames,
  type Connection,
} from "../../api/connections";
import { isNotSetUp } from "../../api/client";
import {
  dataSourceKeys,
  directoryText,
  listDataSources,
  listRelations,
  relationText,
  type DataSourceSummary,
  type Relation,
} from "../../api/dataSources";
import {
  directoryKeys,
  getDirectoryConnectionState,
  listDirectoryConnections,
  listSourceFiles,
  type DirectoryConnection,
} from "../../api/directories";
import { ErrorNote, Loading } from "../../components/Feedback";
import {
  ChevronRightIcon,
  DatabaseIcon,
  FolderIcon,
  PlusIcon,
  SearchIcon,
  ServerIcon,
  TableIcon,
} from "../../components/icons";
import { useAllowed } from "../../shell/session";
import { NewDataSourceDialog } from "./NewDataSourceDialog";
import { RegisterManyDialog } from "./RegisterManyDialog";
import { fileGroups, type FileGroup } from "./files";
import { datasetsByRelation, sourceReading } from "./registered";

/**
 * The address of the connection that is built in: this database itself. It has a hyphen,
 * which no connection's ID can have, so it is never taken for one.
 */
const thisDatabasePath = "/data-sources/connections/this-database";

/** The address of the view where connections are managed, which the heading above the tree opens. */
const connectionsPath = "/data-sources/connections";

const connectionPath = (id: string) =>
  `/data-sources/connections/${encodeURIComponent(id)}`;
const directoryPath = (id: string) =>
  `/data-sources/directories/${encodeURIComponent(id)}`;
const sourcePath = (id: string) =>
  `/data-sources/sources/${encodeURIComponent(id)}`;
const datasetPath = (sourceId: string, id: string) =>
  `${sourcePath(sourceId)}/datasets/${encodeURIComponent(id)}`;

// What a branch is called in the set of branches that are open. A colon is in no ID.
const thisDatabaseBranch = "connection:";
const connectionBranch = (id: string) => `connection:${id}`;
const directoryBranch = (id: string) => `directory:${id}`;

// The two groups of the tree start open, so what is kept of each is that it was closed.
const databasesClosed = "closed:databases";
const directoriesClosed = "closed:directories";
const sourceBranch = (id: string) => `source:${id}`;
const unregisteredBranch = (sourceId: string) => `unregistered:${sourceId}`;

const relationPath = (sourceId: string, relation: Relation) =>
  `${sourcePath(sourceId)}/relations/${encodeURIComponent(relation.schema)}/${encodeURIComponent(relation.name)}`;

/** Where the branches the user opened are kept, for as long as the browser tab is. */
const openKey = "abcdw.dataSources.openBranches";

function readOpen(): Set<string> {
  try {
    const stored: unknown = JSON.parse(sessionStorage.getItem(openKey) ?? "[]");
    return new Set(
      Array.isArray(stored)
        ? stored.filter((each) => typeof each === "string")
        : [],
    );
  } catch {
    return new Set();
  }
}

function storeOpen(open: Set<string>) {
  try {
    sessionStorage.setItem(openKey, JSON.stringify([...open]));
  } catch {
    // Storage is unavailable: the branches stay open for this visit to the page only.
  }
}

/**
 * What a new source is being made for: a connection, or this database when there is none, and
 * a database on it, or, for a connection to a directory, a directory under its own.
 */
interface NewSource {
  connectionId?: string;
  database?: string;
  /** True when the connection is one to a directory. */
  isDirectory?: boolean;
  directory?: string;
}

/** What the branches need to know of the tree they are part of. */
interface Tree {
  /** What was typed to find something, in lower case. Empty when nothing was. */
  wanted: string;
  isOpen: (branch: string) => boolean;
  toggle: (branch: string) => void;
  addSource: (source: NewSource) => void;
  /** Opens the form that registers several tables and views of a source at once. */
  registerMany: (sourceId: string) => void;
  /** Every connection and source there is, which tell what is registered already. */
  connections: Connection[];
  sources: DataSourceSummary[];
}

const matches = (text: string | null, wanted: string) =>
  text !== null && text.toLowerCase().includes(wanted);

/** Whether a source or a dataset is what is being looked for, by its ID or the words of its description. */
const itselfMatches = (
  named: { id: string; description: string | null },
  wanted: string,
) => matches(named.id, wanted) || matches(named.description, wanted);

/** Whether a source, or one of its datasets, is what is being looked for. */
const sourceMatches = (source: DataSourceSummary, wanted: string) =>
  itselfMatches(source, wanted) ||
  matches(source.database, wanted) ||
  matches(source.directory, wanted) ||
  source.datasets.some((dataset) => itselfMatches(dataset, wanted));

/** What a row says when it is pointed at: the description, when there is one, and then what it reads. */
const pointedAt = (description: string | null, reads: string | null) =>
  [description, reads].filter((text) => text !== null).join("\n\n") ||
  undefined;

/**
 * Everything there is to read data from, under three headings. Connections, at the top, shows
 * nothing here: it opens the view where connections are managed beside the list, for those
 * who are shown how a connection signs in. Under it is one tree in two groups, by what a
 * connection goes to: Databases, with this database first, and Directories. Each group has
 * its connections, the sources on each, and the datasets of each source. Beside what is
 * registered the tree shows what is not yet: the databases of a connection's server and the
 * directories under a connection's own that are no source, and the tables, views, and files of
 * a source that are no dataset. Those are asked for when their branch is opened, and each can
 * be registered from here.
 */
export function SourceTree() {
  const allowed = useAllowed();
  const connections = useQuery({
    queryKey: connectionKeys.all,
    queryFn: listConnections,
  });
  const sources = useQuery({
    queryKey: dataSourceKeys.all,
    queryFn: listDataSources,
  });

  // A database that was set up before there were directories says so, and the rest of the tree is shown all the same.
  const directories = useQuery({
    queryKey: directoryKeys.all,
    queryFn: listDirectoryConnections,
    retry: (count, error) => !isNotSetUp(error) && count < 2,
  });
  const [search, setSearch] = useState("");
  const [open, setOpen] = useState(readOpen);
  const [newSource, setNewSource] = useState<NewSource | null>(null);
  const [registeringMany, setRegisteringMany] = useState<string | null>(null);
  const navigate = useNavigate();

  // What is open on the right has its branch opened, so that it can be seen in the tree.
  // It is done once for each thing that is opened, so a branch can be closed again after.
  const openSource = useMatch("/data-sources/sources/:sourceId/*")?.params
    .sourceId;
  const openDataset = useMatch(
    "/data-sources/sources/:sourceId/datasets/:datasetId",
  )?.params.datasetId;
  const openRelation = useMatch(
    "/data-sources/sources/:sourceId/relations/:schema/:name",
  )?.params.name;
  const [shownFor, setShownFor] = useState<string | null>(null);
  const shownNow = `${openSource ?? ""}/${openDataset ?? ""}/${openRelation ?? ""}`;
  if (sources.data && shownNow !== shownFor) {
    setShownFor(shownNow);
    const branches: string[] = [];
    const source = sources.data.find((each) => each.id === openSource);
    if (source) {
      branches.push(
        source.connectionId === null
          ? thisDatabaseBranch
          : source.type === "Directory"
            ? directoryBranch(source.connectionId)
            : connectionBranch(source.connectionId),
      );

      // A source is opened only on the way to one of its datasets, not when it is itself what is open.
      if (openDataset !== undefined || openRelation !== undefined) {
        branches.push(sourceBranch(source.id));
      }

      if (openRelation !== undefined) {
        branches.push(unregisteredBranch(source.id));
      }
    }

    if (branches.some((branch) => !open.has(branch))) {
      const next = new Set([...open, ...branches]);
      setOpen(next);
      storeOpen(next);
    }
  }

  const wanted = search.trim().toLowerCase();
  const tree: Tree = {
    wanted,
    isOpen: (branch) => open.has(branch),
    toggle: (branch) => {
      const next = new Set(open);
      if (!next.delete(branch)) {
        next.add(branch);
      }

      setOpen(next);
      storeOpen(next);
    },
    addSource: setNewSource,
    registerMany: setRegisteringMany,
    connections: connections.data ?? [],
    sources: sources.data ?? [],
  };

  const allSources = sources.data ?? [];

  // A connection to a server and one to a directory never have the same ID, and the kind of a source says which it is on.
  const sourcesOn = (connectionId: string | null, isDirectory = false) =>
    allSources.filter(
      (source) =>
        source.connectionId === connectionId &&
        (source.type === "Directory") === isDirectory,
    );
  const shows = (
    name: string,
    connectionId: string | null,
    isDirectory = false,
  ) =>
    wanted === "" ||
    matches(name, wanted) ||
    sourcesOn(connectionId, isDirectory).some((source) =>
      sourceMatches(source, wanted),
    );
  const shownConnections = (connections.data ?? []).filter((connection) =>
    shows(connection.id, connection.id),
  );
  const shownDirectories = (directories.data ?? []).filter((connection) =>
    shows(connection.id, connection.id, true),
  );
  const showsThisDatabase = shows("this database", null);

  // What is being looked for is shown wherever it is, in a group that was closed too.
  const databasesOpen = wanted !== "" || !open.has(databasesClosed);
  const directoriesOpen = wanted !== "" || !open.has(directoriesClosed);

  return (
    <aside
      className="list-pane"
      aria-label="Connections, sources, and datasets"
    >
      {/* Where connections are managed comes first, and the tree of what is read through them after. */}
      {allowed.seeAdministration && (
        <h2 className="list-pane-section">
          <NavLink
            to={connectionsPath}
            end
            className={({ isActive }) =>
              isActive ? "active list-pane-heading" : "list-pane-heading"
            }
          >
            <span className="tree-toggle">
              <ServerIcon />
            </span>
            Connections
          </NavLink>
        </h2>
      )}

      <section className="list-pane-section">
        <label className="search tree-search">
          <SearchIcon />
          <input
            type="search"
            placeholder="Find a connection, source, or dataset"
            aria-label="Find a connection, source, or dataset"
            value={search}
            onChange={(event) => setSearch(event.target.value)}
          />
        </label>

        {connections.isPending || sources.isPending ? (
          <Loading label="Loading…" />
        ) : connections.isError || sources.isError ? (
          <div className="pad">
            <ErrorNote
              error={connections.error ?? sources.error}
              onRetry={() => {
                void connections.refetch();
                void sources.refetch();
              }}
            />
          </div>
        ) : (
          <>
            <ul className="tree">
              <GroupHeading
                title="Databases"
                open={databasesOpen}
                onToggle={() => tree.toggle(databasesClosed)}
              />
              {databasesOpen && showsThisDatabase && (
                <ThisDatabase sources={sourcesOn(null)} tree={tree} />
              )}
              {databasesOpen &&
                shownConnections.map((connection) => (
                  <ConnectionBranch
                    key={connection.id}
                    connection={connection}
                    sources={sourcesOn(connection.id)}
                    tree={tree}
                  />
                ))}
              {databasesOpen &&
                !showsThisDatabase &&
                shownConnections.length === 0 && (
                  <li className="tree-note">
                    No database has that in its name, or in the name or the
                    description of what is registered on it.
                  </li>
                )}

              <GroupHeading
                title="Directories"
                open={directoriesOpen}
                onToggle={() => tree.toggle(directoriesClosed)}
              />
              {directoriesOpen &&
                shownDirectories.map((connection) => (
                  <DirectoryBranch
                    key={connection.id}
                    connection={connection}
                    sources={sourcesOn(connection.id, true)}
                    tree={tree}
                  />
                ))}
              {directoriesOpen && directories.isPending && (
                <li className="tree-note">Loading…</li>
              )}
              {directoriesOpen && directories.isError && (
                <li className="tree-note">
                  {isNotSetUp(directories.error)
                    ? "Directories are recorded in tables the database does not have yet. Setting it up again on the Administration page creates them."
                    : `The directories could not be listed. ${directories.error.message}`}
                </li>
              )}
              {directoriesOpen &&
                directories.isSuccess &&
                shownDirectories.length === 0 && (
                  <li className="tree-note">
                    {wanted !== ""
                      ? "No directory has that in its name, or in the name or the description of what is registered on it."
                      : allowed.seeAdministration
                        ? "No directory is connected to yet. One is under Connections, above."
                        : "No directory is connected to yet."}
                  </li>
                )}
            </ul>
            <p className="tree-legend">
              What is shown in grey is on a server or in a directory and not
              registered yet. <PlusIcon /> registers it.
            </p>
          </>
        )}
      </section>

      {allSources
        .filter((source) => source.id === registeringMany)
        .map((source) => (
          <RegisterManyDialog
            key={source.id}
            source={source}
            onClose={() => setRegisteringMany(null)}
          />
        ))}

      {newSource && (
        <NewDataSourceDialog
          connectionId={newSource.connectionId}
          database={newSource.database}
          isDirectory={newSource.isDirectory}
          directory={newSource.directory}
          onClose={() => setNewSource(null)}
          onCreated={(id) => {
            setNewSource(null);
            navigate(sourcePath(id));
          }}
        />
      )}
    </aside>
  );
}

/** The heading of one of the two groups of the tree, which folds the group away and brings it back. */
function GroupHeading({
  title,
  open,
  onToggle,
}: {
  title: string;
  open: boolean;
  onToggle: () => void;
}) {
  return (
    <li className="tree-group">
      <h2>
        <button
          type="button"
          className="list-pane-heading"
          aria-expanded={open}
          onClick={onToggle}
        >
          <span className={open ? "tree-toggle open" : "tree-toggle"}>
            <ChevronRightIcon />
          </span>
          {title}
        </button>
      </h2>
    </li>
  );
}

interface RowProps {
  /** How deep the row is in the tree, from 0. */
  level: number;
  icon: ReactNode;
  /** The row's own content: a link to what it stands for, or a button for what is not registered. */
  children: ReactNode;
  /** Whether the row's branch is open, or undefined for a row with nothing under it. */
  open?: boolean;
  /** What the branch holds, for the label of the control that opens it. */
  holds?: string;
  onToggle?: () => void;
  /** What is done to the row's thing from the tree, shown at its end. */
  action?: ReactNode;
  /** The rows under this one, shown while it is open. */
  branch?: ReactNode;
}

/** One row of the tree, with the rows under it when it is open. */
function Row({
  level,
  icon,
  children,
  open,
  holds,
  onToggle,
  action,
  branch,
}: RowProps) {
  return (
    <li>
      <div className="tree-row" style={{ "--level": level } as CSSProperties}>
        {onToggle ? (
          <button
            type="button"
            className={open ? "tree-toggle open" : "tree-toggle"}
            aria-expanded={open}
            aria-label={`${open ? "Hide" : "Show"} ${holds}`}
            onClick={onToggle}
          >
            <ChevronRightIcon />
          </button>
        ) : (
          <span className="tree-toggle" />
        )}
        <span className="tree-icon">{icon}</span>
        {children}
        {action}
      </div>
      {open && branch && <ul>{branch}</ul>}
    </li>
  );
}

interface RowLinkProps {
  to: string;
  end?: boolean;
  title?: string;
  /** True for something that is on a server and not registered, which is shown in grey. */
  unregistered?: boolean;
  children: ReactNode;
}

/** The link of a row to the page of what it stands for. */
function RowLink({ to, end, title, unregistered, children }: RowLinkProps) {
  const name = unregistered ? "tree-link unregistered" : "tree-link";
  return (
    <NavLink
      to={to}
      end={end}
      title={title}
      className={({ isActive }) => (isActive ? `${name} active` : name)}
    >
      {children}
    </NavLink>
  );
}

/** The control at the end of a row that adds something under it or registers it. */
function AddButton({ label, onClick }: { label: string; onClick: () => void }) {
  return (
    <button
      type="button"
      className="icon-button tree-add for-change"
      aria-label={label}
      title={label}
      onClick={onClick}
    >
      <PlusIcon />
    </button>
  );
}

/** The sources to show under a connection: all of them, or those that are being looked for. */
function shownSources(
  sources: DataSourceSummary[],
  name: string,
  wanted: string,
) {
  return wanted === "" || matches(name, wanted)
    ? sources
    : sources.filter((source) => sourceMatches(source, wanted));
}

/** The connection that is built in, with the sources that read this database. */
function ThisDatabase({
  sources,
  tree,
}: {
  sources: DataSourceSummary[];
  tree: Tree;
}) {
  const shown = shownSources(sources, "this database", tree.wanted);
  const open =
    tree.isOpen(thisDatabaseBranch) || (tree.wanted !== "" && shown.length > 0);

  return (
    <Row
      level={0}
      icon={<ServerIcon />}
      open={open}
      holds="the sources that read this database"
      onToggle={() => tree.toggle(thisDatabaseBranch)}
      action={
        <AddButton
          label="New source that reads this database"
          onClick={() => tree.addSource({})}
        />
      }
      branch={
        shown.length === 0 ? (
          <li className="tree-note" style={{ "--level": 1 } as CSSProperties}>
            No source reads this database yet.
          </li>
        ) : (
          shown.map((source) => (
            <SourceBranch key={source.id} source={source} tree={tree} />
          ))
        )
      }
    >
      <RowLink to={thisDatabasePath}>
        <span className="tree-name plain">This database</span>
        <span className="tree-meta">built in</span>
      </RowLink>
    </Row>
  );
}

/**
 * A connection to another server, with the sources on it and, in grey, the databases of
 * its server that are no source yet. The server is asked for those when the branch is opened.
 */
function ConnectionBranch({
  connection,
  sources,
  tree,
}: {
  connection: Connection;
  sources: DataSourceSummary[];
  tree: Tree;
}) {
  const allowed = useAllowed();
  const branch = connectionBranch(connection.id);
  const shown = shownSources(sources, connection.id, tree.wanted);
  const opened = tree.isOpen(branch);
  const open = opened || (tree.wanted !== "" && shown.length > 0);

  // Only a branch the user opened asks the server: looking for something does not.
  const state = useQuery({
    queryKey: connectionKeys.state(connection.id),
    queryFn: () => getConnectionState(connection.id),
    enabled: opened,
  });

  // A database can be a source through another connection to the same server.
  const unregistered = (state.data?.databases ?? []).filter(
    (database) =>
      !sourceReading(connection, database, tree.sources, tree.connections) &&
      (tree.wanted === "" || matches(database, tree.wanted)),
  );
  const unreached = state.data && !state.data.reached;

  return (
    <Row
      level={0}
      icon={<ServerIcon />}
      open={open}
      holds={`the sources and databases of ${connection.id}`}
      onToggle={() => tree.toggle(branch)}
      action={
        <AddButton
          label={`New source on ${connection.id}`}
          onClick={() => tree.addSource({ connectionId: connection.id })}
        />
      }
      branch={
        <>
          {shown.map((source) => (
            <SourceBranch key={source.id} source={source} tree={tree} />
          ))}
          {opened && state.isPending && (
            <li className="tree-note" style={{ "--level": 1 } as CSSProperties}>
              Asking the server for its databases…
            </li>
          )}
          {opened && (unreached || state.isError) && (
            <li className="tree-note" style={{ "--level": 1 } as CSSProperties}>
              The server was not reached, so its other databases are not listed.
            </li>
          )}
          {allowed.change && unregistered.map((database) => (
            <Row
              key={database}
              level={1}
              icon={<DatabaseIcon />}
              action={
                <AddButton
                  label={`Add the database ${database} as a source`}
                  onClick={() =>
                    tree.addSource({ connectionId: connection.id, database })
                  }
                />
              }
            >
              <button
                type="button"
                className="tree-link unregistered"
                title={`${database}, a database on the server that is not a source yet`}
                onClick={() =>
                  tree.addSource({ connectionId: connection.id, database })
                }
              >
                <span className="tree-name">{database}</span>
                <span className="tree-meta">not a source</span>
              </button>
            </Row>
          ))}
          {opened &&
            state.data?.reached &&
            shown.length === 0 &&
            unregistered.length === 0 && (
              <li
                className="tree-note"
                style={{ "--level": 1 } as CSSProperties}
              >
                {tree.wanted === ""
                  ? "Every database on this server is a source already, through another connection."
                  : "Nothing here has that in its name or its description."}
              </li>
            )}
        </>
      }
    >
      <RowLink to={connectionPath(connection.id)}>
        <span className="tree-name">{connection.id}</span>
        {unreached ? (
          <span
            className="tree-meta danger"
            title={state.data.error ?? undefined}
          >
            not reached
          </span>
        ) : (
          <span className="tree-meta">{productNames[connection.kind]}</span>
        )}
      </RowLink>
    </Row>
  );
}

/**
 * A connection to a directory, with the sources that are directories of it and, in grey, the
 * directories in its own that are no source yet. The host looks into the directory when the
 * branch is opened.
 */
function DirectoryBranch({
  connection,
  sources,
  tree,
}: {
  connection: DirectoryConnection;
  sources: DataSourceSummary[];
  tree: Tree;
}) {
  const allowed = useAllowed();
  const branch = directoryBranch(connection.id);
  const shown = shownSources(sources, connection.id, tree.wanted);
  const opened = tree.isOpen(branch);
  const open = opened || (tree.wanted !== "" && shown.length > 0);

  // Only a branch the user opened has the host look: looking for something does not.
  const state = useQuery({
    queryKey: directoryKeys.state(connection.id),
    queryFn: () => getDirectoryConnectionState(connection.id),
    enabled: opened,
  });

  // A directory is a source once, whatever capitals its name is written in.
  const taken = new Set(
    sources.map((source) => (source.directory ?? "").toLowerCase()),
  );
  const unregistered = (state.data?.directories ?? []).filter(
    (directory) =>
      !taken.has(directory.toLowerCase()) &&
      (tree.wanted === "" || matches(directory, tree.wanted)),
  );
  const unreached = state.data && !state.data.reached;
  const addSource = (directory?: string) =>
    tree.addSource({
      connectionId: connection.id,
      isDirectory: true,
      directory,
    });

  return (
    <Row
      level={0}
      icon={<FolderIcon />}
      open={open}
      holds={`the sources and directories of ${connection.id}`}
      onToggle={() => tree.toggle(branch)}
      action={
        <AddButton
          label={`New source on ${connection.id}`}
          onClick={() => addSource()}
        />
      }
      branch={
        <>
          {shown.map((source) => (
            <SourceBranch key={source.id} source={source} tree={tree} />
          ))}
          {opened && state.isPending && (
            <li className="tree-note" style={{ "--level": 1 } as CSSProperties}>
              Looking into the directory…
            </li>
          )}
          {opened && (unreached || state.isError) && (
            <li className="tree-note" style={{ "--level": 1 } as CSSProperties}>
              The directory was not read, so the directories in it are not
              listed.
            </li>
          )}
          {allowed.change &&
            unregistered.map((directory) => (
              <Row
                key={directory}
                level={1}
                icon={<FolderIcon />}
                action={
                  <AddButton
                    label={`Add the directory ${directory} as a source`}
                    onClick={() => addSource(directory)}
                  />
                }
              >
                <button
                  type="button"
                  className="tree-link unregistered"
                  title={`${directory}, a directory that is not a source yet`}
                  onClick={() => addSource(directory)}
                >
                  <span className="tree-name">{directory}</span>
                  <span className="tree-meta">not a source</span>
                </button>
              </Row>
            ))}
          {opened &&
            state.data?.reached &&
            shown.length === 0 &&
            unregistered.length === 0 && (
              <li
                className="tree-note"
                style={{ "--level": 1 } as CSSProperties}
              >
                {tree.wanted === ""
                  ? "There is no directory in it that is not a source already."
                  : "Nothing here has that in its name or its description."}
              </li>
            )}
        </>
      }
    >
      <RowLink to={directoryPath(connection.id)}>
        <span className="tree-name">{connection.id}</span>
        {unreached ? (
          <span
            className="tree-meta danger"
            title={state.data.error ?? undefined}
          >
            not read
          </span>
        ) : (
          <span className="tree-meta">directory</span>
        )}
      </RowLink>
    </Row>
  );
}

/**
 * A source, with its datasets and, under a branch of their own, the tables and views it
 * could read, or the files its directory holds, that are no dataset of it yet.
 */
function SourceBranch({
  source,
  tree,
}: {
  source: DataSourceSummary;
  tree: Tree;
}) {
  const branch = sourceBranch(source.id);
  const found = tree.wanted !== "" && !itselfMatches(source, tree.wanted);
  const datasets = found
    ? source.datasets.filter((dataset) => itselfMatches(dataset, tree.wanted))
    : source.datasets;
  const open = tree.isOpen(branch) || (found && datasets.length > 0);

  const isDirectory = source.type === "Directory";

  return (
    <Row
      level={1}
      icon={isDirectory ? <FolderIcon /> : <DatabaseIcon />}
      open={open}
      holds={`the datasets of ${source.id}`}
      onToggle={() => tree.toggle(branch)}
      branch={
        <>
          {datasets.map((dataset) => (
            <Row key={dataset.id} level={2} icon={<TableIcon />}>
              <RowLink
                to={datasetPath(source.id, dataset.id)}
                title={pointedAt(
                  dataset.description,
                  `Reads ${relationText(dataset.backingRelation)}`,
                )}
              >
                <span className="tree-name">{dataset.id}</span>
              </RowLink>
            </Row>
          ))}
          {isDirectory ? (
            <UnregisteredFiles source={source} tree={tree} />
          ) : (
            <UnregisteredRelations source={source} tree={tree} />
          )}
        </>
      }
    >
      <RowLink
        to={sourcePath(source.id)}
        end
        title={pointedAt(
          source.description,
          isDirectory
            ? `Holds the files of ${directoryText(source.directory)}`
            : source.database === null
              ? null
              : `Reads the database ${source.database}`,
        )}
      >
        <span className="tree-name">{source.id}</span>
        <span className="tree-meta">
          {source.datasetCount}
          <span className="visually-hidden">
            {source.datasetCount === 1 ? " dataset" : " datasets"}
          </span>
        </span>
      </RowLink>
    </Row>
  );
}

/**
 * The tables and views a source could read that are no dataset of it yet. There can be many,
 * and for a source on another server they are fetched from it, so they have a branch of
 * their own, which asks when it is opened.
 */
function UnregisteredRelations({
  source,
  tree,
}: {
  source: DataSourceSummary;
  tree: Tree;
}) {
  const branch = unregisteredBranch(source.id);
  const open = tree.isOpen(branch);
  const navigate = useNavigate();
  const { state } = useLocation();

  const relations = useQuery({
    queryKey: dataSourceKeys.relations(source.id),
    queryFn: () => listRelations(source.id),
    enabled: open,
  });
  const registered = datasetsByRelation(source, tree.sources);
  const unregistered = (relations.data ?? []).filter(
    (relation) =>
      !registered.has(relationText(relation)) &&
      (tree.wanted === "" || matches(relationText(relation), tree.wanted)),
  );

  // Registering is done on the source's page, which is told which table or view was picked.
  const register = (relation: Relation) =>
    navigate(sourcePath(source.id), {
      state: {
        ...state,
        register: { schema: relation.schema, name: relation.name },
      },
    });

  return (
    <Row
      level={2}
      icon={<TableIcon />}
      open={open}
      holds={`the tables and views of ${source.id} that are not registered`}
      onToggle={() => tree.toggle(branch)}
      action={
        <AddButton
          label={`Register several tables and views of ${source.id}`}
          onClick={() => tree.registerMany(source.id)}
        />
      }
      branch={
        relations.isPending ? (
          <li className="tree-note" style={{ "--level": 3 } as CSSProperties}>
            Looking for tables and views…
          </li>
        ) : relations.isError ? (
          <li className="tree-note" style={{ "--level": 3 } as CSSProperties}>
            They could not be listed. {relations.error.message}
          </li>
        ) : unregistered.length === 0 ? (
          <li className="tree-note" style={{ "--level": 3 } as CSSProperties}>
            {tree.wanted === ""
              ? "Every table and view is registered."
              : "None has that in its name."}
          </li>
        ) : (
          unregistered.map((relation) => (
            <Row
              key={relationText(relation)}
              level={3}
              icon={<TableIcon />}
              action={
                <AddButton
                  label={`Register ${relationText(relation)} as a dataset of ${source.id}`}
                  onClick={() => register(relation)}
                />
              }
            >
              <RowLink
                to={relationPath(source.id, relation)}
                unregistered
                title={`${relationText(relation)}, which is not a dataset yet`}
              >
                <span className="tree-name">{relationText(relation)}</span>
              </RowLink>
            </Row>
          ))
        )
      }
    >
      <button
        type="button"
        className="tree-link unregistered"
        onClick={() => tree.toggle(branch)}
      >
        <span className="tree-name plain">Not registered</span>
        {relations.data && (
          <span className="tree-meta">{unregistered.length}</span>
        )}
      </button>
    </Row>
  );
}

/**
 * The files of a source's directory that no dataset takes yet. The host lists them when the
 * branch is opened. Files whose names differ only in their digits, as the files of one export
 * do from day to day, are shown as one line, with the pattern that takes them all.
 */
function UnregisteredFiles({
  source,
  tree,
}: {
  source: DataSourceSummary;
  tree: Tree;
}) {
  const allowed = useAllowed();
  const branch = unregisteredBranch(source.id);
  const open = tree.isOpen(branch);
  const navigate = useNavigate();
  const { state } = useLocation();

  const files = useQuery({
    queryKey: directoryKeys.files(source.id),
    queryFn: () => listSourceFiles(source.id),
    enabled: open,
  });
  const unregistered = fileGroups(
    (files.data ?? [])
      .filter((file) => file.datasetId === null)
      .map((file) => file.name),
  ).filter(
    (group) =>
      tree.wanted === "" ||
      matches(group.pattern, tree.wanted) ||
      group.files.some((file) => matches(file, tree.wanted)),
  );

  // Registering is done on the source's page, which is told which files were picked.
  const register = (group: FileGroup) =>
    navigate(sourcePath(source.id), {
      state: {
        ...state,
        registerFiles: { file: group.files[0], pattern: group.pattern },
      },
    });

  return (
    <Row
      level={2}
      icon={<TableIcon />}
      open={open}
      holds={`the files of ${source.id} that are not registered`}
      onToggle={() => tree.toggle(branch)}
      branch={
        files.isPending ? (
          <li className="tree-note" style={{ "--level": 3 } as CSSProperties}>
            Looking for files…
          </li>
        ) : files.isError ? (
          <li className="tree-note" style={{ "--level": 3 } as CSSProperties}>
            They could not be listed. {files.error.message}
          </li>
        ) : unregistered.length === 0 ? (
          <li className="tree-note" style={{ "--level": 3 } as CSSProperties}>
            {tree.wanted === ""
              ? "Every file is a file of a dataset."
              : "None has that in its name."}
          </li>
        ) : (
          unregistered.map((group) => (
            <Row
              key={group.pattern}
              level={3}
              icon={<TableIcon />}
              action={
                <AddButton
                  label={`Register ${group.pattern} as a dataset of ${source.id}`}
                  onClick={() => register(group)}
                />
              }
            >
              {/* Whoever may not register is shown the files and is offered nothing to do with them. */}
              <button
                type="button"
                className="tree-link unregistered"
                title={
                  group.files.length === 1
                    ? `${group.pattern}, a file that is not a dataset yet`
                    : `${group.files.length} files that are not a dataset yet: ${group.files.join(", ")}`
                }
                disabled={!allowed.change}
                onClick={() => register(group)}
              >
                <span className="tree-name">{group.pattern}</span>
                {group.files.length > 1 && (
                  <span className="tree-meta">{group.files.length} files</span>
                )}
              </button>
            </Row>
          ))
        )
      }
    >
      <button
        type="button"
        className="tree-link unregistered"
        onClick={() => tree.toggle(branch)}
      >
        <span className="tree-name plain">Not registered</span>
        {files.data && (
          <span className="tree-meta">{unregistered.length}</span>
        )}
      </button>
    </Row>
  );
}
