import { readFileSync } from 'node:fs'
import path from 'node:path'
import type { APIRequestContext } from '@playwright/test'
import { readEnvironment, repoRoot, sql } from '../support/environment.ts'
import { put } from './calls.ts'

// What the tests of a report with a selection are written over: the customers, orders, lines,
// and products of the cases the core's tests keep, in the database and in the semantic layer,
// and the report of version 3 the core's tests keep over them.

const kept = (...at: string[]): Record<string, any> =>
  JSON.parse(readFileSync(path.join(repoRoot, 'tests', 'AbcDw.Core.Tests', ...at), 'utf8'))

/** The cases a selection is routed along a path in: the rows of the four tables, and what each case is to give. */
export const cases = () => kept('Semantic', 'Paths', 'Fixtures', 'filter-cases.json')

/**
 * The report of version 3 the core's tests keep: what all customers come to, a table of the
 * customers with their orders and lines, and a table of the customers with their open orders.
 * One product control narrows the whole first table along `orders.lines.product`, with a
 * match asked for, and only the open orders of the second along `open-orders.lines.product`.
 * A period narrows the orders of the first.
 */
export const customerSales = () => kept('Reporting', 'Fixtures', 'customer-sales.v3.report.json')

/** What a case of the file expects: the rows of the customers, and what each branch opens into. */
export const expected = (caseId: string): { customerRows: (number | null)[][]; expansions: Record<string, Record<string, number[]>> } =>
  cases().cases.find((each: { id: string }) => each.id === caseId).expected

const literal = (value: unknown) =>
  value === null ? 'NULL' : typeof value === 'number' ? String(value) : `'${String(value).replaceAll("'", "''")}'`

const rowsOf = (rows: Record<string, unknown>[], ...fields: string[]) =>
  rows.map((row) => `(${fields.map((field) => literal(row[field])).join(', ')})`).join(', ')

/**
 * Puts the rows of the file in four tables the consumer may read, defines the four
 * populations in the semantic layer with the expressions the file gives, a product and a
 * customer each stood for by their name, and maps them to the tables.
 */
export async function seedSales(request: APIRequestContext, database: string) {
  const file = cases()
  const { data, fieldExpressions: said } = file
  sql(
    readEnvironment(),
    `
    CREATE TABLE reference.product (code varchar(10) NOT NULL PRIMARY KEY, title varchar(40));
    CREATE TABLE reference.customer (customer_no int NOT NULL PRIMARY KEY, title varchar(40));
    CREATE TABLE reference.sale (sale_no int NOT NULL PRIMARY KEY, customer_ref int, placed date, state varchar(10), header_net decimal(12, 2));
    CREATE TABLE reference.sale_item (item_no int NOT NULL PRIMARY KEY, sale_ref int, product_ref varchar(10), net decimal(12, 2));
    GRANT SELECT ON reference.product, reference.customer, reference.sale, reference.sale_item TO abcdw_consumer;
    INSERT INTO reference.product VALUES ${rowsOf(data.products, 'code', 'name')};
    INSERT INTO reference.customer VALUES ${rowsOf(data.customers, 'id', 'name')};
    INSERT INTO reference.sale VALUES ${rowsOf(data.orders, 'id', 'customer', 'placed-on', 'status', 'header-amount')};
    INSERT INTO reference.sale_item VALUES ${rowsOf(data.lines, 'id', 'order', 'product', 'amount')};
    `,
    database,
  )

  const worked = (of: string, id: string, kind: string) => ({ id, kind, expression: said[of][id] })
  const define = (definition: { pluralId: string }) => put(request, `/api/semantic/populations/${definition.pluralId}`, { definition })

  const products = {
    singularId: 'product',
    pluralId: 'products',
    pluralName: 'Products',
    entityAttributeFields: [
      { id: 'code', kind: 'text' },
      { id: 'name', kind: 'text' },
    ],
    keyFields: ['code'],
    representationField: 'name',
  }
  const customersAlone = {
    singularId: 'customer',
    pluralId: 'customers',
    pluralName: 'Customers',
    entityAttributeFields: [
      { id: 'id', kind: 'integer' },
      { id: 'name', kind: 'text' },
    ],
    keyFields: ['id'],
    representationField: 'name',
  }
  const ordersAlone = {
    singularId: 'order',
    pluralId: 'orders',
    pluralName: 'Orders',
    entityAttributeFields: [
      { id: 'id', kind: 'integer' },
      { id: 'placed-on', kind: 'date' },
      { id: 'status', kind: 'text' },
      { id: 'header-amount', kind: 'number' },
      worked('order', 'is-open', 'boolean'),
    ],
    entityRelationFields: [{ id: 'customer', target: 'customer' }],
    keyFields: ['id'],
  }
  const lines = {
    singularId: 'line',
    pluralId: 'lines',
    pluralName: 'Lines',
    entityAttributeFields: [
      { id: 'id', kind: 'integer' },
      { id: 'amount', kind: 'number' },
    ],
    entityRelationFields: [
      { id: 'order', target: 'order' },
      { id: 'product', target: 'product' },
    ],
    keyFields: ['id'],
  }
  const orders = {
    ...ordersAlone,
    entityAttributeFields: [...ordersAlone.entityAttributeFields, worked('order', 'line-count', 'integer'), worked('order', 'revenue', 'number')],
    entityPopulationFields: [{ id: 'lines', target: 'lines', relation: 'order' }],
    populationSubsetFields: [{ id: 'open-orders', target: 'orders', expression: said.orders['open-orders'] }],
    populationAttributeFields: [worked('orders', 'total-revenue', 'number')],
  }
  const customers = {
    ...customersAlone,
    entityAttributeFields: [
      ...customersAlone.entityAttributeFields,
      worked('customer', 'order-count', 'integer'),
      worked('customer', 'revenue', 'number'),
      worked('customer', 'header-revenue', 'number'),
      worked('customer', 'open-count', 'integer'),
      worked('customer', 'open-revenue', 'number'),
      worked('customer', 'large-count', 'integer'),
      worked('customer', 'large-revenue', 'number'),
      worked('customer', 'inline-open-revenue', 'number'),
    ],
    entityPopulationFields: [
      { id: 'orders', target: 'orders', relation: 'customer' },
      { id: 'open-orders', target: 'orders', expression: said.customer['open-orders'] },
      { id: 'large-orders', target: 'orders', expression: said.customer['large-orders'] },
    ],
    populationAttributeFields: [
      worked('customers', 'customer-count', 'integer'),
      worked('customers', 'total-revenue', 'number'),
      worked('customers', 'total-header-revenue', 'number'),
      worked('customers', 'total-open-revenue', 'number'),
      worked('customers', 'total-large-revenue', 'number'),
    ],
  }

  // Each population is there before what names it: the customers and the orders first as they are by themselves,
  // the lines that are of orders next, and then both with what they have of what they lead to.
  await define(products)
  await define(customersAlone)
  await define(ordersAlone)
  await define(lines)
  await define(orders)
  await define(customers)

  const map = (population: string, table: string, fields: [string, string][]) =>
    put(request, `/api/semantic/populations/${population}/mapping`, {
      definition: {
        population,
        core: { dataset: { schema: 'reference', name: table }, fields: fields.map(([field, column]) => ({ field, column: { name: column } })) },
      },
    })
  await map('products', 'product', [
    ['code', 'code'],
    ['name', 'title'],
  ])
  await map('customers', 'customer', [
    ['id', 'customer_no'],
    ['name', 'title'],
  ])
  await map('orders', 'sale', [
    ['id', 'sale_no'],
    ['customer', 'customer_ref'],
    ['placed-on', 'placed'],
    ['status', 'state'],
    ['header-amount', 'header_net'],
  ])
  await map('lines', 'sale_item', [
    ['id', 'item_no'],
    ['order', 'sale_ref'],
    ['product', 'product_ref'],
    ['amount', 'net'],
  ])
}
