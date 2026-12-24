import { useQuery } from '@tanstack/react-query'
import type { ReactNode } from 'react'
import { Outlet } from 'react-router'
import { administrationKeys, getDatabase } from '../../api/administration'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { Split } from '../../components/Split'
import { FeatureHeader } from '../../shell/FeatureHeader'
import { useAllowed } from '../../shell/session'
import { AdministrationList } from './AdministrationList'
import { AgentCard } from './AgentCard'
import { ConnectionKindsCard } from './ConnectionKindsCard'
import { ShapesCard } from './ShapesCard'
import { ConnectionsCard } from './ConnectionsCard'
import { DatabaseCard } from './DatabaseCard'
import { EnvironmentCard } from './EnvironmentCard'
import { SecretsCard } from './SecretsCard'
import { SignInMethodsCard } from './SignInMethodsCard'
import { ApiUsersCard } from './ApiUsersCard'
import { UsersCard } from './UsersCard'

/**
 * The Administration feature: what the deployment calls itself, how it is set up, and who has
 * access to it. Its sections are listed on the left, and the one that is picked is open on the
 * right. An administrator changes what is here, an engineer reads it, and it is not for a
 * consumer.
 */
export function AdministrationPage() {
  const allowed = useAllowed()
  return allowed.seeAdministration ? (
    <div className="feature">
      <FeatureHeader title="Administration" summary="What this deployment calls itself, how it is set up, and who has access to it." />
      <Split list={<AdministrationList />}>
        <Outlet />
      </Split>
    </div>
  ) : (
    <EmptyState title="Administration is not for your role">
      How this deployment is set up is read by engineers and changed by administrators. An administrator can give you
      another role.
    </EmptyState>
  )
}

/** One section, beside the list: its heading, what it is for, and under that what it holds. */
function Section({ id, title, intro, children }: { id: string; title: string; intro?: ReactNode; children: ReactNode }) {
  return (
    <section className="detail" aria-labelledby={id}>
      <header className="detail-header">
        <div>
          <h2 id={id}>{title}</h2>
          {intro && <p className="muted admin-intro">{intro}</p>}
        </div>
      </header>
      <div className="detail-body">{children}</div>
    </section>
  )
}

export function EnvironmentSection() {
  return (
    <Section
      id="environment"
      title="Environment"
      intro="What this deployment calls itself, so that someone with more than one open can tell at a glance which one they are in. It is shown on the button at the top of the navigation. All of it is optional, and it is kept in the database: one that is restored from another deployment's backup says what that one said until it is changed here."
    >
      <EnvironmentCard />
    </Section>
  )
}

export function DatabaseSection() {
  const database = useQuery({ queryKey: administrationKeys.database, queryFn: getDatabase })

  return (
    <Section
      id="engine"
      title="Engine"
      intro={
        database.data && (
          <>
            This deployment runs on <strong>{database.data.engine}</strong> and keeps everything in one database.
            The engine and the connection are settings of the host. They are shown here, and changed in the host's
            configuration.
          </>
        )
      }
    >
      {database.isPending && <Loading />}
      {database.isError && <ErrorNote error={database.error} onRetry={() => database.refetch()} />}
      {database.data && <DatabaseCard database={database.data} />}
      {database.data && <ShapesCard />}
    </Section>
  )
}

export function UsersSection() {
  return (
    <Section
      id="users"
      title="Users"
      intro="Who may sign in to this deployment, what each may do, and how they sign in. A consumer sees what the warehouse holds, an engineer also changes it, and an administrator also changes what is under Administration. What someone changes is recorded under their name. A user signs in with a password, or with one of the sign-in methods: an identity provider or an Active Directory domain the organisation already has, which says who someone is. A system that is no browser, such as what starts a refresh from outside, is an API user, which signs in with a token."
    >
      <UsersCard />
      <ApiUsersCard />
      <SignInMethodsCard />
    </Section>
  )
}

export function SecretsSection() {
  return (
    <Section
      id="secrets"
      title="Secrets"
      intro="The passwords, keys, and whatever else lets AbcDw into another system. A secret has a name, by which a connection says what it signs in with, and a value, which is never shown and never kept as it was typed."
    >
      <SecretsCard />
    </Section>
  )
}

export function AgentsSection() {
  return (
    <Section
      id="agents"
      title="Agents"
      intro="An agent is something a user chats with, which reads what the warehouse holds and proposes changes for them, with the access that user has and no more. Whether this deployment offers one, and which providers and models may answer for it, is said here. Where one is offered, everyone who is signed in finds it at the foot of the navigation, and chats with it in a panel beside the page. So far the agent reads what the warehouse holds for a user, with that user's access: reference data, data sources, transformations, and validations. It proposes changes to them, each of which that user confirms before it is made. How the deployment is set up it cannot see yet."
    >
      <AgentCard />
    </Section>
  )
}

export function ConnectionsSection() {
  return (
    <Section
      id="connection-kinds"
      title="Connections"
      intro="A connection says how to get into a server that holds data: where it is and which login to use. It is made, changed, and deleted here and nowhere else. The Data Sources page shows the connections there are and registers sources on them. What the database can connect to depends on its engine, on what is installed in it, and on what its login may do, and what a kind of connection needs is installed here too."
    >
      <ConnectionKindsCard />
      <ConnectionsCard />
    </Section>
  )
}
