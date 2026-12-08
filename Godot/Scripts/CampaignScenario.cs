using System;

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
        core.EnableCrewAgency();
        core.EnableCollectiveAgency();
        core.EnableShipConstitution();
        core.EnableEconomy(new EconomyDesign(3000, 500, 1000, 800, 500, 6000, 90, 200,
            500000, 10000000, 10000), 12000000, 2000000, 5000);
        core.EnableResearch();
        var earth = new Settlement("earth", "Earth orbital station", 149597870.7, 0,
            new CargoStock(10000000, 100000000, 200000000, 100000000, 30000000, 2000000),
            new CargoStock(4, 1, 2, 3, 5, 10), 1000000);
        var mars = new Settlement("mars", "Mars orbital settlement", 227939200, 46 * Math.PI / 180,
            new CargoStock(4000000, 30000000, 100000000, 40000000, 40000000, 500000),
            new CargoStock(6, 3, 3, 4, 2, 12), 1000000);
        core.EnableCampaign("earth", 200000, 20000000, 30000000, 100000000, 3000, new[] { earth, mars });
        var capacity = new CargoStock(50000000, 150000000, 300000000, 150000000, 150000000, 10000000);
        core.EnableSettlementIndustry("earth", 500,
            new CargoStock(510000, 1010000, 10000, 10000, 1000, 1000),
            new CargoStock(0, 0, 10000, 10000, 2000, 1000), capacity,
            new CargoStock(8000000, 80000000, 100000000, 80000000, 20000000, 1000000));
        core.EnableSettlementIndustry("mars", 200,
            new CargoStock(195000, 390000, 5000, 1000, 20000, 100),
            new CargoStock(0, 0, 5000, 2000, 10000, 100), capacity,
            new CargoStock(4000000, 80000000, 80000000, 40000000, 40000000, 500000));
        core.EnableSettlementGovernance("earth", CivicCharter.CooperativeCouncil);
        core.EnableSettlementGovernance("mars", CivicCharter.IndustrialDirectorate);
        core.EnableSettlementResearch("earth", 6, 2000);
        core.EnableSettlementResearch("mars", 12, 1000);
        core.EnableFreight();
        core.EnableEnterprises();
        core.EnableFrontier();
        core.EnableSettlementDemographics("earth", 650, new[] { new PopulationCohort(10, 60), new PopulationCohort(25, 200, 30), new PopulationCohort(40, 200, 30), new PopulationCohort(70, 40, 10) });
        core.EnableSettlementDemographics("mars", 260, new[] { new PopulationCohort(10, 20), new PopulationCohort(25, 80, 12), new PopulationCohort(40, 80, 12), new PopulationCohort(70, 20, 4) });
        core.EnableSettlementWorks("earth");
        core.EnableSettlementWorks("mars");
        return new CampaignNavigation(core);
    }
}
