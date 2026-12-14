// The starter ontology of the development setup: what the business behind the development data
// talks about. The data is a wholesaler's. Customers place sales orders for products, the
// orders are shipped and now and then returned, and a sales team works with accounts through
// their contacts. The data itself is in ../source-server and ../warehouse.
//
// It is written as the API takes it, each definition after the ones it names, and seed.mjs
// registers it. Nothing here names a table: where each of these is found in the warehouse is
// for mappings to say, which come later.

/** Markdown as it is written in this file, without the indentation it has here. */
function text(strings) {
  const lines = strings.join('').replace(/^\n/, '').replace(/\n[ ]*$/, '').split('\n')
  const indent = Math.min(...lines.filter((line) => line.trim() !== '').map((line) => line.match(/^ */)[0].length))
  return lines.map((line) => line.slice(indent)).join('\n')
}

/**
 * A population, by what it is called and what one of its members is called: `Sales Orders`, each
 * of them a `Sales Order`. Its ID follows the singular.
 */
const population = (id, name, singularName, more = {}) => ({ kind: 'Population', id, name, singularName, ...more })

/** A relation, by what it runs between. Its ID is the three, joined by two hyphens. */
const relation = (source, predicate, target, name, more = {}) => ({
  kind: 'Relation',
  id: `${source}--${predicate}--${target}`,
  name,
  ...more,
})

const rule = (id, name, subject, statement, more = {}) => ({ kind: 'Rule', id, name, subject, statement, ...more })

/** The subjects the objects are filed under. A domain has to be there before anything is filed under it. */
export const domains = [
  {
    id: 'master-data',
    name: 'Master Data',
    description: 'What every other subject refers to: the parties the business deals with and the products it sells.',
  },
  {
    id: 'sales',
    name: 'Sales',
    description: 'Selling to customers: what was ordered, by whom, and what came back.',
  },
  {
    id: 'fulfilment',
    name: 'Fulfilment',
    description: 'Getting what was ordered to the customer.',
  },
  {
    id: 'customer-relations',
    name: 'Customer Relations',
    description: 'The organizations the sales team works with, the people who speak for them, and what was done with them.',
  },
]

/** The populations, the relations, and the rules, each after the ones it names. */
export const objects = [
  // Parties: who the business deals with.

  population('party', 'Parties', 'Party', {
    domains: ['master-data'],
    tags: ['core'],
    documentation: text`
      A person or an organization the business deals with: someone it sells to, works with, or employs.

      A party is one party however many parts it plays. An organization that buys from the business and is looked after by the sales team is a customer and an account at once, and still one organization.
    `,
  }),
  population('person', 'People', 'Person', {
    subsetOf: ['party'],
    domains: ['master-data'],
    documentation: 'A human being the business deals with: an employee, or someone who speaks for an organization.',
  }),
  population('organization', 'Organizations', 'Organization', {
    subsetOf: ['party'],
    domains: ['master-data'],
    documentation: 'A company or another body the business deals with as one, whoever speaks for it.',
  }),
  rule('party-is-person-or-organization', 'Party is a person or an organization', 'party', 'Every party is either a person or an organization, and never both.', {
    references: ['person', 'organization'],
    domains: ['master-data'],
    documentation: text`
      A subset says only that every person is a party and every organization is one. That there is nothing else a party can be, and that nothing is both, is said here.
    `,
  }),
  population('customer', 'Customers', 'Customer', {
    subsetOf: ['party'],
    domains: ['master-data', 'sales'],
    tags: ['core'],
    documentation: text`
      A party the business sells to: one that has placed a sales order, or has been set up to place one.

      A customer is registered in one country. It stays a customer when it is deactivated: what it ordered still says who ordered it.

      ## Easily taken for

      - An **account** is an organization the sales team works with. It need not have bought anything, and then it is a prospect and no customer.
      - A **contact** is a person who speaks for an account. The customer is the organization that orders, not the person who calls.
    `,
  }),
  population('active-customer', 'Active Customers', 'Active Customer', {
    subsetOf: ['customer'],
    membership: 'Exact',
    domains: ['sales'],
    documentation: 'A customer the business takes orders from today. A customer that was deactivated places no new orders, and keeps the ones it placed.',
  }),
  rule('active-customer-is-not-deactivated', 'Active customer is not deactivated', 'active-customer', 'An active customer is a customer that has not been deactivated.', {
    domains: ['sales'],
  }),
  population('employee', 'Employees', 'Employee', {
    subsetOf: ['person'],
    domains: ['master-data'],
    documentation: 'A person who works for the business.',
  }),

  // Products and what is ordered of them.

  population('product', 'Products', 'Product', {
    domains: ['master-data'],
    tags: ['core'],
    documentation: text`
      Something the business sells, told apart by its SKU and sold under a name, in a category, at a price for one unit.

      A product that is discontinued is no longer offered. It stays a product: the orders that were placed for it still say what they were for.
    `,
  }),
  rule('product-has-one-sku', 'Product has one SKU', 'product', 'Every product has a SKU, and no two products have the same SKU.', {
    domains: ['master-data'],
    tags: ['identity'],
  }),
  population('sales-order', 'Sales Orders', 'Sales Order', {
    domains: ['sales'],
    tags: ['core'],
    documentation: text`
      An order a customer placed for products, from the moment it is taken until it is shipped or cancelled.

      ## Where it stands

      | Status | Meaning |
      | --- | --- |
      | Open | Taken, and neither shipped nor cancelled yet. |
      | Shipped | Handed to a carrier. |
      | Cancelled | Called off before it was shipped. |

      Each status is a population of its own, so that a rule or a relation can speak of shipped orders alone.

      ## What it is worth

      What was ordered is on its **order lines**. The value of a sales order is the sum of its lines: how many units of each product, at the price agreed for it.
    `,
  }),
  population('open-order', 'Open Orders', 'Open Order', {
    subsetOf: ['sales-order'],
    membership: 'Exact',
    domains: ['sales'],
    tags: ['order-status'],
    documentation: 'A sales order that was taken and is still to be shipped.',
  }),
  population('shipped-order', 'Shipped Orders', 'Shipped Order', {
    subsetOf: ['sales-order'],
    membership: 'Exact',
    domains: ['sales', 'fulfilment'],
    tags: ['order-status'],
    documentation: 'A sales order that has left for the customer.',
  }),
  population('cancelled-order', 'Cancelled Orders', 'Cancelled Order', {
    subsetOf: ['sales-order'],
    membership: 'Exact',
    domains: ['sales'],
    tags: ['order-status'],
    documentation: 'A sales order that was called off before it was shipped. It stays on record, and counts for nothing that was sold.',
  }),
  rule('sales-order-has-one-status', 'Sales order has one status', 'sales-order', 'Every sales order is exactly one of open, shipped, or cancelled.', {
    references: ['open-order', 'shipped-order', 'cancelled-order'],
    domains: ['sales'],
    tags: ['order-status'],
    documentation: text`
      The three populations of orders by status do not say this by themselves. Each says that its members are sales orders, and not that an order cannot be in two of them, or in none.
    `,
  }),
  rule('open-order-awaits-shipping', 'Open order awaits shipping', 'open-order', 'An open order is a sales order that has been neither shipped nor cancelled.', {
    references: ['shipped-order', 'cancelled-order'],
    domains: ['sales'],
    tags: ['order-status'],
  }),
  rule('shipped-order-has-left', 'Shipped order has left', 'shipped-order', 'A shipped order is a sales order that was handed to a carrier, and the moment it left is known.', {
    domains: ['sales', 'fulfilment'],
    tags: ['order-status'],
  }),
  rule('cancelled-order-is-never-shipped', 'Cancelled order is never shipped', 'cancelled-order', 'A cancelled order is a sales order that was called off before it was shipped, and it is not shipped afterwards.', {
    references: ['shipped-order'],
    domains: ['sales'],
    tags: ['order-status'],
  }),
  population('order-line', 'Order Lines', 'Order Line', {
    domains: ['sales'],
    documentation: text`
      One product on one sales order: how many units, and at what price each.

      The price is the one agreed for this order. It is kept on the line, so that a later change to the price of the product leaves the order as it was.
    `,
  }),
  rule('order-line-has-quantity', 'Order line has a quantity', 'order-line', 'An order line is for one unit of its product or more.', {
    references: ['product'],
    domains: ['sales'],
  }),

  // What happens to an order after it was taken.

  population('shipment', 'Shipments', 'Shipment', {
    domains: ['fulfilment'],
    documentation: 'A sales order on its way to the customer: handed to a carrier, with what the carrier reports of it since.',
  }),
  population('return', 'Returns', 'Return', {
    domains: ['sales', 'fulfilment'],
    documentation: 'Goods of a sales order that the customer sent back, with the day they came back and the reason given.',
  }),

  // The sales team's side: whom it works with.

  population('account', 'Accounts', 'Account', {
    subsetOf: ['organization'],
    domains: ['customer-relations'],
    tags: ['core'],
    documentation: text`
      An organization the sales team works with, whether or not it has bought anything yet. Each account has one owner in the sales team and is counted under one segment, by the size of its business.

      An account that buys is also a **customer**. The two are kept by different people for different ends: the sales team keeps the account to know whom it is talking to, and order handling keeps the customer to know who ordered.
    `,
  }),
  population('customer-account', 'Customer Accounts', 'Customer Account', {
    subsetOf: ['customer', 'account'],
    membership: 'Exact',
    domains: ['customer-relations', 'sales'],
    documentation: text`
      An account that is also a customer: one organization, known to the sales team as an account and to order handling as a customer.

      It has no rule of its own. Being both is all there is to it.
    `,
  }),
  population('prospect', 'Prospects', 'Prospect', {
    subsetOf: ['account'],
    membership: 'Exact',
    domains: ['customer-relations'],
    documentation: 'An account that has not bought anything yet: the sales team works with it, and it has placed no sales order.',
  }),
  rule('prospect-has-not-ordered', 'Prospect has not ordered', 'prospect', 'A prospect is an account that is not a customer: it has placed no sales order.', {
    references: ['customer', 'sales-order'],
    domains: ['customer-relations'],
  }),
  population('contact', 'Contacts', 'Contact', {
    subsetOf: ['person'],
    domains: ['customer-relations'],
    documentation: 'A person who speaks for an account: the one the sales team calls, writes to, and meets.',
  }),
  population('activity', 'Activities', 'Activity', {
    domains: ['customer-relations'],
    documentation: 'Something the sales team did with a contact: a call, an email, a meeting, or a note.',
  }),

  // How they relate, each with what must hold for it.

  relation('customer', 'places', 'sales-order', 'Customer places Sales Order', {
    domains: ['sales'],
    documentation: 'Whose order it is: the customer that asked for the products and is to receive them.',
  }),
  rule('sales-order-has-one-customer', 'Sales order has one customer', 'customer--places--sales-order', 'Every sales order is placed by exactly one customer. A customer may have placed many sales orders, or none yet.', {
    domains: ['sales'],
    tags: ['cardinality'],
  }),
  relation('sales-order', 'contains', 'order-line', 'Sales Order contains Order Line', {
    domains: ['sales'],
    documentation: 'What was ordered: one line for each product on the order.',
  }),
  rule('order-line-is-on-one-order', 'Order line is on one order', 'sales-order--contains--order-line', 'Every order line is on exactly one sales order, and every sales order has at least one line.', {
    domains: ['sales'],
    tags: ['cardinality'],
  }),
  relation('order-line', 'is-for', 'product', 'Order Line is for Product', {
    domains: ['sales'],
    documentation: 'Which product a line orders.',
  }),
  rule('order-line-has-one-product', 'Order line has one product', 'order-line--is-for--product', 'Every order line is for exactly one product. A product may be on many lines, or on none.', {
    domains: ['sales'],
    tags: ['cardinality'],
  }),
  relation('shipment', 'delivers', 'sales-order', 'Shipment delivers Sales Order', {
    domains: ['fulfilment'],
    documentation: 'Which order a shipment carries to the customer.',
  }),
  rule('shipment-delivers-a-shipped-order', 'Shipment delivers a shipped order', 'shipment--delivers--sales-order', 'Every shipment delivers exactly one sales order, and that order is a shipped order.', {
    references: ['shipped-order'],
    domains: ['fulfilment'],
    tags: ['cardinality', 'order-status'],
  }),
  relation('return', 'is-for', 'sales-order', 'Return is for Sales Order', {
    domains: ['sales', 'fulfilment'],
    documentation: 'Which order the goods that came back were sold on.',
  }),
  rule('return-follows-shipping', 'Return follows shipping', 'return--is-for--sales-order', 'Goods are returned only from a sales order that was shipped.', {
    references: ['shipped-order'],
    domains: ['sales', 'fulfilment'],
    tags: ['order-status'],
  }),
  relation('contact', 'works-for', 'account', 'Contact works for Account', {
    domains: ['customer-relations'],
    documentation: 'Which account a contact speaks for.',
  }),
  rule('contact-works-for-one-account', 'Contact works for one account', 'contact--works-for--account', 'Every contact works for exactly one account. An account may have many contacts, or none.', {
    domains: ['customer-relations'],
    tags: ['cardinality'],
  }),
  relation('activity', 'involves', 'contact', 'Activity involves Contact', {
    domains: ['customer-relations'],
    documentation: 'With whom something was done.',
  }),
  rule('activity-involves-one-contact', 'Activity involves one contact', 'activity--involves--contact', 'Every activity involves exactly one contact.', {
    domains: ['customer-relations'],
    tags: ['cardinality'],
  }),
  relation('employee', 'owns', 'account', 'Employee owns Account', {
    domains: ['customer-relations'],
    documentation: 'Who in the sales team looks after an account.',
  }),
  rule('account-has-one-owner', 'Account has one owner', 'employee--owns--account', 'Every account has exactly one owner, who is an employee. An employee may own many accounts, or none.', {
    domains: ['customer-relations'],
    tags: ['cardinality'],
  }),
]
