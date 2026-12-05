# Storefront 4.2

Released 3 December 2026. Every till moves to this build with `deploy.ps1 -Force`.

![Build status](https://ci.example.com/storefront/main/badge.svg)

## How checkout works now

Prices are taken once, when the basket is checked out, and each line is rounded on its own. A refused card goes back to the price step, never to an empty basket.

![Checkout flow](checkout-flow.png)

![The old basket page](basket-page-4.1.png)

The gift card page keeps the card you picked when you come back to it:

![The gift card page](./gift-card-page.png)

## What's new

- **Archive an order.** A finished order leaves the list. Nothing in it is lost, and it comes back with Restore.
- **Gift cards** keep their value across visits.

## Upgrading

Run this once on each till, from the checkout:

```
pwsh ./deploy.ps1 -Force
storefront up
```

## Versions

| Part | Version | Changed |
|---|---|---|
| Storefront | 4.2.0 | yes |
| Checkout | 2.6 | yes |
| Plugin | 0.9.2 | no |

> Questions about this release go to the orders agent.
