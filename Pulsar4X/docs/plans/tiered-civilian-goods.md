# Tiered civilian goods

Status: third pass built, 30 Dec 2026 (tests: `CivilianTiersTests`). A trial on its own branch.

## What we want

We give food, consumer goods, luxury goods and medical supplies tiers. Each higher tier takes one unit of the tier below and one unit of something else, and makes two units of the new tier, so the total mass stays the same. Better tiers make people happier. For food, consumer goods and luxury goods, one research line per category sets how many steps we can combine. Medical supplies instead climb through separate, named medical techs and use produced parts.

## What the game had before

- `ColonyNeeds` feeds people 0.5 kg of food a day and draws consumer goods, medical supplies and luxury goods once a month.
- Satisfaction is a 0-100 target built from points (`ColonyNeeds.Breakdown`): base 50, each of the three goods +10 when met, food short -20. Food itself has no positive line.
- Food variety from blends adds up to +10 (`BlendMath.VarietyBonus`).
- The three goods are factory recipes on the `manufacturing` line. Farms grow food on their own and take no food jobs.
- Recipes stay locked until a scenario's starting items or a tech unlocks them.

## Our design

### Tiers are ordinary goods

Each tier is an ordinary processed material with an optional `CivilianTier` entry: the need it serves (`food`, `consumer-goods`, `medical-supplies`, `luxury-goods`), its tier and its happiness multiplier. The existing goods are tier 1 and stay unchanged. Consumer, luxury and medical tiers run on the factory's `manufacturing` line. Combined food runs only in a Food Works.

### Recipes

| Good | Tier | Inputs | Output | Points | kWh |
|---|---|---|---|---|---|
| Prepared Meals | food 2 | 1,000 Food (two kinds) | 1,000 | 5 | 500 |
| Banquet Cuisine | food 3 | 500 Prepared Meals + 500 Food (three kinds) | 1,000 | 5 | 500 |
| Quality Goods | consumer 2 | 25 Consumer Goods + 25 Electronics | 50 | 25 | 200 |
| Premium Goods | consumer 3 | 25 Quality Goods + 25 Zero-G Alloy | 50 | 100 | 500 |
| Artisan Luxuries | luxury 2 | 10 Luxury Goods + 10 Titanium | 20 | 120 | 1000 |
| Exquisite Luxuries | luxury 3 | 10 Artisan Luxuries + 10 Zero-G Crystal | 20 | 120 | 1200 |
| Advanced Medical Supplies | medical 2 | 10 Medical Supplies + 10 Control Units | 20 | 50 | 270 |
| Regenerative Medicine | medical 3 | 10 Advanced Medical Supplies + 10 Precision Assemblies | 20 | 100 | 500 |

Combined food is made from the one Food pile. Consumer and luxury goods combine with existing materials, so their batches keep the mass but add to the stock of that category.

A colony eats far more food than goods (8,000 people eat 4,000 kg a day, and a standard Food Works has 100 points a day), so food batches are large and cheap: 5 points per 1,000 kg.

The top consumer and luxury tiers take zero-G goods. Their techs do not open those: the player also researches Orbital Industry (4,000 RP, after Industrial Base) for Zero-G Alloy and the Zero-G Module, and Zero-G Crystal Growth (3,000 RP, after Orbital Industry) for Zero-G Crystal. Both goods are made on a zero-G line in orbit.

### Farms

There are four kinds of farm. Every farm grows Food from 1 kg of water a kg and records its kind in the Food's blend. The Farm (and its freightable twin, the Prefab Farm) is the field farm and the Hydroponics Hall the hydroponic farm; both keep their ids and names. Only the Fish Farm and the Lab Farm are new.

| Farm | Kind | Yield | Power |
|---|---|---|---|
| Farm, Prefab Farm | Crops | 1.25x on a habitable world, 1x elsewhere; 2,000 kg a day at the standard Farm size | 1 kWh/kg |
| Hydroponics Hall | Greens | 1x anywhere, 3,000 kg a day at the standard size as a bio specialist | 1.5 kWh/kg |
| Fish Farm | Fish | 1.5x with open water (hydrosphere 30 % or more on a habitable world), 0.5x elsewhere | 1 kWh/kg |
| Lab Farm | Lab Protein | 1x anywhere | 2 kWh/kg |

Power is per kilogram of the farm's plain output; a farm's installed load stays the same whatever its world's yield. The field farm gets a bonus on habitable worlds but no penalty elsewhere, because Luna Concord, Mars HQ and Ceres HQ start with Farms on worlds that are not habitable and a 0.5x yield would leave Luna Concord short of food. The Hydroponics Hall keeps its output and now uses more power than a Farm; no scenario starts with one, and the NPC planner still builds it.

All farms share the colony's food cap, which counts every tier of food. Researching Diversified Farming gives the player a stock design of the Fish Farm and the Lab Farm.

### Food Works

Combining food needs a Food Works, a site-built facility with its own `food-processing` line: 100 points a day at the standard size, enough for 20,000 kg of combined food a day. Factories cannot make combined food. Researching Food Processing gives the player a stock design.

### The food mix

A kind of food counts toward a tier when it makes up at least 10 % of the ingredients, whatever its origin.

- Prepared Meals needs two kinds in the Food pile.
- Banquet Cuisine needs three kinds across its Prepared Meals and Food together.

A queued job whose mix falls short waits in the queue and takes no food. The jobs behind it on the line carry on, and it resumes by itself once the mix is right. The player sees why on the job in the production panel, for example "Needs 2 kinds of food at 10% each (now Crops 95%, Fish 5%)", and on the recipe before queueing it.

### Cost per kilogram

Each tier costs more per kilogram than the one below, counting the inputs' own costs.

| Good | Industry points | kWh |
|---|---|---|
| Food | 1.000 | 1.2 |
| Prepared Meals | 1.005 | 1.7 |
| Banquet Cuisine | 1.008 | 1.9 |
| Consumer Goods | 2.7 | 12.6 |
| Quality Goods | 4.2 | 19.3 |
| Premium Goods | 5.1 | 32.3 |
| Luxury Goods | 7.0 | 62.0 |
| Artisan Luxuries | 9.5 | 81.8 |
| Exquisite Luxuries | 12.8 | 121.3 |
| Medical Supplies | 6.3 | 30.3 |
| Advanced Medical Supplies | 7.8 | 34.5 |
| Regenerative Medicine | 10.3 | 48.3 |

### Room under the cap

We keep the 0-100 scale and make room for the tiers by lowering the basic bonuses. Consumer goods, medical supplies and luxuries met give +5 each instead of +10. Plenty of water and food variety now top out at +6 instead of +10. Shortage penalties stay as they are. The tier bonuses keep their size: they are still reckoned on 10 points. Basic colonies now grow a little more slowly and no longer reach the +5 % output bonus above 80 satisfaction on their own; we leave both as they are.

### Bonus

We read x1.25 as a multiplier on a fixed 10 satisfaction points for each category.

- Tier 1: x1.00, +0
- Tier 2: x1.25, +2.5
- Tier 3: x1.4375 (a smaller second step of x1.15), +4.4

The points are 10 x (multiplier - 1), weighted by the share of the need each tier supplied. The multiplier lives on each good in the data, so we can tune it there.

### Consumption

People take the best tier in stock first and fall back to lower tiers for the rest. The bonus is counted over the month and shows as its own line in the satisfaction breakdown, only while that need is met.

### Food variety

Tiers sit beside the food variety bonus. There is one Food pile. Each entry of its blend names a kind (Crops, Greens, Fish, Lab Protein) and an origin, such as "Fish from Earth HQ", so a new kind or a new origin each adds a type. Colonies under 5,000 people grow the bare kind. Starting stock and the old default "Staple Rations" count as Crops with no origin, and older "Harvest" and "Hydroponics" tags count as Crops and Greens.

A food blend keeps 8 entries. Each kind keeps its largest entry however small, so a new farm's daily trickle builds up instead of falling into "Other". Entries over the 8 join their own kind's largest entry, so no kind is lost. Combined food keeps the blend of the ingredients it was made from. Variety is measured once, over all the food people ate last month (before the first month, over the whole store). The tier bonus rewards the preparation and variety rewards the range of ingredients, so the two add up and neither counts the other.

To keep the names apart from the blend grades (Fresh, Gourmet; Fine, Rare), the top food tier is Banquet Cuisine and the luxury tiers are Artisan Luxuries and Exquisite Luxuries.

### Dull diet

A large colony tires of one food. The penalty is -5 x size x dullness. Size grows with the log of the population, from 0 at 10,000 people to 1 at 1,000,000. Dullness is 1 with one food type and falls to 0 at three effective types. It shows as "Dull diet" from -0.5.

### Worked example

A colony of 100,000 people eats only Prepared Meals made from its own Crops and Fish, two balanced types.

- Food quality: +2.5
- Food variety: 6 x (1 - exp(-1 / 1.5)) = +2.9
- Dull diet: -5 x 0.5 x 0.5 = -1.3
- Food in all: +4.1

With Banquet Cuisine from four balanced kinds, the same colony gets +4.4 quality, +5.2 variety and no dull diet: +9.6.

### Research

| Tech | Parent | Levels | Cost (RP) | Unlocks |
|---|---|---|---|---|
| Diversified Farming | Agronomy 1 | 1 | 1,000 | Fish Farm and Lab Farm |
| Food Processing | Diversified Farming 1 | 2 | 1,000 / 2,000 | Food Works and Prepared Meals; Banquet Cuisine |
| Consumer Design | Industrial Base 1 | 2 | 1,000 / 2,000 | Quality Goods; Premium Goods |
| Luxury Craft | Industrial Base 1 | 2 | 1,500 / 3,000 | Artisan Luxuries; Exquisite Luxuries |
| Diagnostic Medicine | Life Sciences 1 | 1 | 1,500 | Advanced Medical Supplies, Regenerative Therapy |
| Regenerative Therapy | Diagnostic Medicine 1 | 1 | 3,000 | Regenerative Medicine |

The six techs add 16,000 RP in all (9,000 RP for their first levels). Counted from the root, the whole food line costs 5,500 RP, consumer 3,500, luxury 5,000 and medical 5,000.

### Scenarios and NPCs

We change no scenario's colonies. The new goods start locked for the player and the Earth blocs, so every scenario starts and feeds its people as before. NPC AI is out of scope. NPCs may still research the new techs, as they pick the cheapest open ones, but the NPC top-up (`RunIndustryPlan`) never makes tiered goods. Only Offer stock calls that top-up, and only on colonies that are not the player's, so the guard does not stop a player's warehouse administrator: the administrator makes a tiered good when a queued job needs it as an input.

## What we built

- `TemplateFiles/civilianGoods.json` holds the eight goods, `TemplateFiles/civilianFacilities.json` the Fish Farm, the Lab Farm and the Food Works (their stock designs are in the Warp Tech Start designs), and `TemplateFiles/techs-civilian.json` the six techs; `techs.json` only links them to their parents.
- `FarmKinds` shares the farms' growth over their kinds.
- `CivilianTiers` draws a need best tier first. `ColonyNeedsDB` keeps last month's bonus for each need.
- The satisfaction breakdown shows "Food quality", "Consumer goods quality", "Medical supplies quality" and "Luxury goods quality".
- The colony's needs view, the Colony Needs cargo filter, the good inspector and the industry map know the tiered goods.

## Defaults

- Three tiers per category, counting the existing good as tier 1.
- Every farm grows Food and records its kind in the blend.
- The field farm gains 1.25x on habitable worlds and keeps 1x elsewhere; the Hydroponics Hall uses 1.5 kWh/kg.
- A kind of food counts toward a tier's mix from 10 %. A job short of kinds waits and resumes by itself.
- The bonus is satisfaction only; growth, deaths and migration stay as they are.
- Days of stock and the farms' food cap count every tier of food.
- The player queues each tier by hand, or with a stock rule's Make target.
- Scrap from tiered consumer and luxury goods is reckoned as the plain good's.

## Left out

- Medical tiers are satisfaction only for now. Later they may also improve growth and shortage deaths.
- Food traded from another faction as a required input: a recipe cannot ask for a blend's origin yet.
- NPC production and trade of tiered goods. The NPC AI's food days and soldiers' rations still count plain Food only.
- Blends on the consumer, luxury and medical tiers.
- The blended market's food panel still shows only the plain Food pile.

## Open questions

1. Should the Fish Farm's 1.5x and 0.5x be softened to match the field farm's gentler 1.25x and 1x?
2. Is 10 % of each kind the right mix for the food tiers?
3. Should starting stock count as a kind of its own, or be seeded with the kinds its colony grows?
