# Tiered civilian goods

Status: plan, 30 Dec 2026. A trial on its own branch.

## What we want

We give food, consumer goods, luxury goods and medical supplies tiers. Each higher tier takes one unit of the tier below and one unit of something else, and makes two units of the new tier, so the total mass stays the same. Better tiers make people happier. For food, consumer goods and luxury goods, one research line per category sets how many steps we can combine. Medical supplies instead climb through separate, named medical techs and use produced parts.

## What the game has today

- `ColonyNeeds` feeds people 0.5 kg of food a day and draws consumer goods, medical supplies and luxury goods once a month.
- Satisfaction is a 0-100 target built from points (`ColonyNeeds.Breakdown`): base 50, each of the three goods +10 when met, food short -20. Food itself has no positive line.
- Food variety from blends adds up to +10 (`BlendMath.VarietyBonus`).
- The three goods are factory recipes on the `manufacturing` line. Farms grow food on their own and take no food jobs.
- Recipes stay locked until a scenario's starting items or a tech unlocks them.

## Our design

### Tiers are ordinary goods

Each tier is an ordinary processed material with an optional `CivilianTier` entry: the need it serves (`food`, `consumer-goods`, `medical-supplies`, `luxury-goods`), its tier and its happiness multiplier. The existing goods are tier 1 and stay unchanged. All new recipes run on the factory's `manufacturing` line, so the player queues them like any other good.

### Recipes

| Good | Tier | Inputs | Output |
|---|---|---|---|
| Cultured Protein | food 1 | 1,000 water | 1,000 |
| Fresh Produce | food 1 | 950 water + 50 fertiliser | 1,000 |
| Prepared Meals | food 2 | 500 Food + 500 Cultured Protein | 1,000 |
| Gourmet Cuisine | food 3 | 500 Prepared Meals + 500 Fresh Produce | 1,000 |
| Quality Goods | consumer 2 | 25 Consumer Goods + 25 Electronics | 50 |
| Premium Goods | consumer 3 | 25 Quality Goods + 25 Carbon Fibre | 50 |
| Fine Luxuries | luxury 2 | 10 Luxury Goods + 10 Titanium | 20 |
| Rare Luxuries | luxury 3 | 10 Fine Luxuries + 10 Precision Assemblies | 20 |
| Advanced Medical Supplies | medical 2 | 10 Medical Supplies + 10 Control Units | 20 |
| Regenerative Medicine | medical 3 | 10 Advanced Medical Supplies + 10 Precision Assemblies | 20 |

Food has no second edible good today, so we add two companion foods. They count as tier 1 food. Consumer and luxury goods combine with existing materials, so their batches keep the mass but add to the stock of that category.

A colony eats far more food than goods (8,000 people eat 4,000 kg a day, and a standard factory has 100 manufacturing points a day), so food batches are large and cheap: 5 points per 1,000 kg.

### Bonus

We read x1.25 as a multiplier on a category's 10 satisfaction points. Food has no positive line, so we give it the same notional 10 points.

- Tier 1: x1.00, +0
- Tier 2: x1.25, +2.5
- Tier 3: x1.4375 (a smaller second step of x1.15), +4.4

The points are 10 x (multiplier - 1), weighted by the share of the need each tier supplied. The multiplier lives on each good in the data, so we can tune it there.

### Consumption

People take the best tier in stock first and fall back to lower tiers for the rest. Companion foods are eaten after plain Food, so they stay available for recipes. The bonus is counted over the month and shows as its own line in the satisfaction breakdown, only while that need is met.

### Food variety

Tiers sit beside the food variety bonus. Variety rewards where plain food comes from; tiers reward what we make of it. Keeping both leaves existing scenarios as they are.

### Research

| Tech | Parent | Levels | Cost (RP) | Unlocks |
|---|---|---|---|---|
| Food Processing | Agronomy 1 | 2 | 1,000 / 2,000 | Cultured Protein and Prepared Meals; Fresh Produce and Gourmet Cuisine |
| Consumer Design | Industrial Base 1 | 2 | 1,000 / 2,000 | Quality Goods; Premium Goods and Carbon Fibre |
| Luxury Craft | Industrial Base 1 | 2 | 1,500 / 3,000 | Fine Luxuries; Rare Luxuries |
| Diagnostic Medicine | Life Sciences 1 | 1 | 1,500 | Advanced Medical Supplies, Regenerative Therapy |
| Regenerative Therapy | Diagnostic Medicine 1 | 1 | 3,000 | Regenerative Medicine |

### Scenarios and NPCs

We change no scenario. The new goods start locked, so every scenario starts and feeds its people as before. NPC AI is out of scope.

## Defaults

- Three tiers per category, counting the existing good as tier 1.
- The bonus is satisfaction only; growth, deaths and migration stay as they are.
- Days of stock count every tier; the farms' food cap still counts plain Food only.
