import { api } from './client'
import type { UserRole } from './session'

// The endpoints for the deployment's sign-in methods: the ways of signing in besides the
// password AbcDw keeps. A method names the secret it is let into its provider with, and no
// answer holds the secret. And the endpoints for whom a password is taken from.

/** What a sign-in method says of a provider that speaks OpenID Connect. */
export interface OpenIdConnectSettings {
  /** The address the provider is known by, such as https://sso.example.com/realms/main. */
  authority: string
  /** The ID the provider gave the deployment when it was registered there. */
  clientId: string
  /** The claim that holds what the provider calls someone, by which a user is told the first time they come. */
  nameClaim: string
  /** The claim that names the groups someone is in, for a method that gives roles for groups, or null for one that gives none. */
  groupClaim: string | null
  /** The scopes the provider is asked for besides `openid profile email`, with a blank between them, or null for no other. */
  scopes: string | null
}

/**
 * Who a method lets in, of those its provider says signed in there: only users an administrator
 * added, everyone, who is made a user as a consumer the first time they come, or whoever the
 * provider's groups give a role, each time they sign in.
 */
export type WhoGetsIn = 'ThoseAdded' | 'Everyone' | 'ThoseWithARole'

/** A group at a method's provider, and the role it gives whoever is in it. */
export interface GroupRole {
  /** The group as the provider names it: a name, a path, or an ID, or a role the provider has of its own. */
  group: string
  role: UserRole
}

/**
 * What kind of provider a method asks: one that speaks OpenID Connect, which a browser signs in
 * at, or an Active Directory domain, which checks a name and a password that are typed here, or
 * reads the ticket a browser has for whoever is signed in to Windows.
 */
export type SignInMethodKind = 'OpenIdConnect' | 'ActiveDirectory'

/** How the connection to a directory is encrypted: from its first byte, or right after it is opened. Never not at all. */
export type DirectoryEncryption = 'Ldaps' | 'StartTls'

/** A certificate a method trusts. */
export interface TrustedCertificate {
  /** Whose certificate it is. */
  subject: string
  /** Until when it is good. */
  expiresAt: string
  /** Its SHA-256 fingerprint. */
  sha256: string
}

/** What a sign-in method says of an Active Directory domain. */
export interface ActiveDirectorySettings {
  /** The name or the address of a domain controller, or the name of the domain. */
  server: string
  /** The port the controller is asked on. */
  port: number
  encryption: DirectoryEncryption
  /** The certificates that vouch for the controller, as PEM text, or null when the host's own authorities do. */
  trustedCertificates: string | null
  /** Whose those certificates are. */
  trusted: TrustedCertificate[]
  /** Whether the method takes a name and a password that are typed. */
  takesPassword: boolean
  /**
   * The account of the domain that reads the tickets browsers send, for a method that signs in
   * whoever is signed in to Windows on a PC of the domain. Null for one that does not. Its
   * password is the secret the method names.
   */
  serviceAccount: string | null
}

/** A way of signing in to the deployment besides the password AbcDw keeps. */
export interface SignInMethod {
  /** The method's ID, which is part of the address the provider sends people back to. */
  id: string
  /** What the method is called where people pick it, as in "Sign in with Contoso". */
  name: string
  kind: SignInMethodKind
  /** False for a method that is kept and not offered. */
  isEnabled: boolean
  /**
   * The name of the secret the method is let into its provider with, or null when it names none.
   * For an Active Directory that reads tickets, it holds the password of the account that reads them.
   */
  secret: string | null
  /** What a method of the kind OpenIdConnect says of its provider. Null for one of another kind. */
  openIdConnect: OpenIdConnectSettings | null
  /** What a method of the kind ActiveDirectory says of its directory. Null for one of another kind. */
  activeDirectory: ActiveDirectorySettings | null
  whoGetsIn: WhoGetsIn
  /** Which role each of the provider's groups gives, for a method that lets in those with a role. */
  groupRoles: GroupRole[]
  /** For how many hours someone who came in through the method stays signed in. */
  sessionHours: number
  /**
   * The address the provider sends people back to, which the provider is given when the
   * deployment is registered with it. Null for a method no browser is sent away for.
   */
  callbackUrl: string | null
  /** How many users sign in with the method. */
  userCount: number
  createdAt: string
  createdBy: string | null
  changedAt: string
  changedBy: string | null
}

/** The deployment's sign-in methods, and the address a provider is given for one. */
export interface SignInMethods {
  /** The address the provider of a method sends people back to, with `{id}` where the method's ID stands. */
  callbackUrl: string
  /**
   * The name an Active Directory domain is to have the deployment registered under, as a service
   * of the account that reads tickets: `HTTP/` and the name people reach the deployment by.
   */
  serviceName: string
  methods: SignInMethod[]
}

/** A method as it is asked for: everything as it is to be from now on, with what its kind needs and nothing of another kind. */
export interface SignInMethodDraft {
  id: string
  name: string
  kind: SignInMethodKind
  isEnabled: boolean
  secret: string | null
  openIdConnect: OpenIdConnectSettings | null
  activeDirectory: {
    server: string
    port: number | null
    encryption: DirectoryEncryption
    trustedCertificates: string | null
    takesPassword: boolean
    serviceAccount: string | null
  } | null
  whoGetsIn: WhoGetsIn
  groupRoles: GroupRole[]
  sessionHours: number
}

/** What the provider of a method said of itself when it was asked just now. */
export interface SignInMethodTrial {
  /** Who a provider that speaks OpenID Connect says it is, and where it is asked. Null for a method of another kind. */
  issuer: string | null
  authorizationEndpoint: string | null
  tokenEndpoint: string | null
  /** True when the method names a secret the deployment does not have. */
  secretIsMissing: boolean
  /** What an Active Directory said of itself. Null for a method of another kind. */
  directory: DirectoryTrial | null
}

/** What an Active Directory said of itself when it was asked just now, and the certificate it presented. */
export interface DirectoryTrial {
  /** The domain it keeps, such as contoso.local. */
  domain: string
  /** What the controller that answered calls itself, when it says. */
  domainController: string | null
  /** Whether something vouches for the certificate it presented. Nobody signs in with the method until something does. */
  isTrusted: boolean
  /** Why nothing vouches for it, when nothing does. */
  whyNotTrusted: string | null
  certificateSubject: string
  certificateIssuer: string
  certificateExpiresAt: string
  /** The certificate's SHA-256 fingerprint, to compare with what whoever runs the directory says it is. */
  certificateSha256: string
  /** The certificate as PEM text, which the method can be told to trust. */
  certificatePem: string
  /**
   * What the directory has of the account that reads tickets, for a method that has one. Null
   * when the method has none, when the deployment does not have the secret the method names, or
   * when nothing vouches for the certificate: a password is shown to no directory that nothing
   * vouches for.
   */
  serviceAccount: ServiceAccountTrial | null
}

/** What a directory has of the account that reads the tickets browsers send. */
export interface ServiceAccountTrial {
  /** The account, as the directory writes its name. */
  account: string
  /** Whether the directory takes the account with the password the method's secret holds. */
  isTaken: boolean
  /** The services the directory has the account registered for. */
  services: string[]
  /** The service a browser asks the domain for a ticket for, at the address this page is at. */
  serviceName: string
  /** Whether that service is among those the account is registered for. Until it is, a browser gets no ticket. */
  isRegistered: boolean
  /** Whether the account says that it takes tickets encrypted with AES, which are the ones that are read. */
  takesAes: boolean
}

/** The ports a directory is asked on unless a method says another: encrypted from the first byte, and encrypted once opened. */
export const directoryPorts: Record<DirectoryEncryption, number> = { Ldaps: 636, StartTls: 389 }

/** The claim a method takes for what its provider calls someone when it names no other. */
export const defaultNameClaim = 'preferred_username'

/** The claim a method that gives roles for groups reads the groups from when it names no other. */
export const defaultGroupClaim = 'groups'

export const maxSignInMethodIdLength = 40
export const maxSignInMethodNameLength = 60

/** For how many hours someone who came in through a method stays signed in: when it says nothing else, and at the least and the most. */
export const defaultSessionHours = 10
export const minSessionHours = 1
export const maxSessionHours = 168

export const signInMethodKeys = {
  all: ['sign-in-methods'] as const,
}

const path = (id: string) => `/administration/sign-in-methods/${encodeURIComponent(id)}`

export const getSignInMethods = () => api.get<SignInMethods>('/administration/sign-in-methods')

export const addSignInMethod = (method: SignInMethodDraft) => api.post<SignInMethod>('/administration/sign-in-methods', method)

/** Changes everything of a method but its ID. One that stops being offered signs out the users who sign in with it. */
export const changeSignInMethod = (method: SignInMethodDraft) => api.put<SignInMethod>(path(method.id), method)

/** Takes a method away, which no user may still sign in with. */
export const removeSignInMethod = (id: string) => api.delete<void>(path(id))

/** Asks the provider of a method what it says of itself, to see that it answers. Nobody is signed in. */
export const trySignInMethod = (id: string) => api.post<SignInMethodTrial>(`${path(id)}/try`, {})

/** Whom the password AbcDw keeps is taken from. */
export interface PasswordSignIn {
  /** True when a password is taken from administrators alone, and everyone else signs in with a sign-in method. */
  administratorsOnly: boolean
  /** The users who have a password and are no administrators: the ones kept out when passwords are for administrators alone. */
  usersKeptOut: string[]
}

export const passwordSignInKeys = {
  all: ['password-sign-in'] as const,
}

export const getPasswordSignIn = () => api.get<PasswordSignIn>('/administration/password-sign-in')

/**
 * Says whom a password is taken from. Kept for administrators alone, everyone else who signed in
 * with a password is signed out.
 */
export const setPasswordSignIn = (administratorsOnly: boolean) =>
  api.put<PasswordSignIn>('/administration/password-sign-in', { administratorsOnly })
