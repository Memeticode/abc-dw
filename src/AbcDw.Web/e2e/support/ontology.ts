import type { APIRequestContext } from '@playwright/test'
import { expect } from './app.ts'

// What the tests of the ontology start from: definitions written in a line, registered through
// the API, so that a test drives in the browser only what it is about.

/** What a definition can say besides its ID and its name. */
interface More {
  documentation?: string
  domains?: string[]
  tags?: string[]
  comment?: string
}

/** A population, by what it is called and what one of its members is called: `Sales Orders`, each a `Sales Order`. */
export const population = (
  id: string,
  name: string,
  singularName: string,
  more: More & { subsetOf?: string[]; membership?: 'Constrained' | 'Exact' } = {},
) => ({
  kind: 'Population',
  id,
  name,
  singularName,
  ...more,
})

export const relation = (source: string, predicate: string, target: string, name: string, more: More = {}) => ({
  kind: 'Relation',
  id: `${source}--${predicate}--${target}`,
  name,
  ...more,
})

export const rule = (id: string, name: string, subject: string, statement: string, more: More & { references?: string[] } = {}) => ({
  kind: 'Rule',
  id,
  name,
  subject,
  statement,
  ...more,
})

/** Registers definitions one after another, in the order given: each after the ones it names. */
export async function register(request: APIRequestContext, ...definitions: object[]) {
  for (const definition of definitions) {
    const answer = await request.post('/api/ontology/objects', { data: definition })
    expect(answer.status(), await answer.text()).toBe(201)
  }
}

/** Changes an object to what a definition says, which is the whole of what it is to say. */
export async function change(request: APIRequestContext, definition: { id: string }) {
  const answer = await request.put(`/api/ontology/objects/${definition.id}`, { data: definition })
  expect(answer.status(), await answer.text()).toBe(200)
}

/** Adds a knowledge domain, which has to be there before anything is filed under it. */
export async function addDomain(request: APIRequestContext, id: string, name: string, description?: string) {
  const answer = await request.post('/api/ontology/domains', { data: { id, name, description } })
  expect(answer.status(), await answer.text()).toBe(201)
}

/**
 * A small ontology of selling. A customer and a supplier are parties, and a key account is a
 * customer. Customers place sales orders, which contain products, and employees manage
 * employees. Three rules: one about customers that refers to sales orders, one about placing
 * an order, and one about sales orders that refers to the rule about placing one. Everything
 * of selling is filed under Sales, and what is shared under Master Data.
 */
export async function registerSales(request: APIRequestContext) {
  await addDomain(request, 'sales', 'Sales', 'Selling to customers, from the offer to the invoice.')
  await addDomain(request, 'master-data', 'Master Data', 'What every other subject refers to.')
  await register(
    request,
    population('party', 'Parties', 'Party', {
      domains: ['master-data'],
      tags: ['core'],
      documentation: '# Party\n\nA person or an organization the business deals with.\n\n- It can be a customer, a supplier, or both.\n- It is known by its **legal name**.',
    }),
    population('customer', 'Customers', 'Customer', {
      subsetOf: ['party'],
      membership: 'Exact',
      domains: ['sales', 'master-data'],
      tags: ['core'],
      documentation: 'A party that has bought something, or has agreed to.',
    }),
    population('supplier', 'Suppliers', 'Supplier', { subsetOf: ['party'], domains: ['master-data'] }),
    population('key-account', 'Key Accounts', 'Key Account', { subsetOf: ['customer'], domains: ['sales'] }),
    population('sales-order', 'Sales Orders', 'Sales Order', {
      domains: ['sales'],
      documentation: 'An order a customer placed, whether or not it was delivered.',
    }),
    population('product', 'Products', 'Product', { domains: ['master-data'] }),
    population('employee', 'Employees', 'Employee'),
    relation('customer', 'places', 'sales-order', 'Customer places Sales Order', { domains: ['sales'] }),
    relation('sales-order', 'contains', 'product', 'Sales Order contains Product', { domains: ['sales'] }),
    relation('employee', 'manages', 'employee', 'Employee manages Employee'),
    rule('customer-has-ordered', 'Customer has ordered', 'customer', 'A customer has placed at least one sales order.', {
      references: ['sales-order', 'customer--places--sales-order'],
      domains: ['sales'],
    }),
    rule('order-has-one-customer', 'Order has one customer', 'customer--places--sales-order', 'Every sales order is placed by exactly one customer.', {
      references: ['customer', 'sales-order'],
      domains: ['sales'],
    }),
    rule('large-order-is-approved', 'Large order is approved', 'sales-order', 'A sales order above the approval limit was approved by an employee before it was confirmed.', {
      references: ['employee', 'order-has-one-customer'],
      tags: ['approval'],
    }),
  )
}
