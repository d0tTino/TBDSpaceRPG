using System;
using System.Linq;

using SpaceRpg.Simulation;

public static class CampaignScenario
{
    public static CampaignNavigation Create()
    {
        const long year = SimulationCore.SecondsPerYear;
        var core = SimulationCore.Create(new[]
        {
            new CrewMember("a", "Morgan", "Engineer", -30 * year, EngineeringSkill: 90),
            new CrewMember("b", "Sana", "Scientist", -25 * year, EngineeringSkill: 55, Priority: CrewPriority.Learning),
            new CrewMember("c", "Ilya", "Pilot", -29 * year, EngineeringSkill: 20),
            new CrewMember("d", "Rhea", "Medic", -33 * year, EngineeringSkill: 15, Priority: CrewPriority.Social)
        }, new ConsumptionRates(1000, 2000), 100000, 4000000, 10000000);
        core.EnableLifeCycles(populationCapacity: 6);
        core.DelegateMaintenance();
        core.EnableEconomy(new EconomyDesign(3000, 500, 1000, 800, 500, 6000, 90, 200,
            500000, 10000000, 10000), 12000000, 2000000, 5000);
        var earth = new Settlement("earth", "Earth orbital station", 149597870.7, 0,
            new CargoStock(10000000, 100000000, 200000000, 100000000, 20000000, 1000000),
            new CargoStock(4, 1, 2, 3, 5, 10), 1000000);
        var mars = new Settlement("mars", "Mars orbital settlement", 227939200, 46 * Math.PI / 180,
            new CargoStock(4000000, 30000000, 100000000, 40000000, 40000000, 500000),
            new CargoStock(6, 3, 3, 4, 2, 12), 1000000);
        core.EnableCampaign("earth", 200000, 20000000, 30000000, 100000000, 3000, new[] { earth, mars });
        return new CampaignNavigation(core);
    }
}
