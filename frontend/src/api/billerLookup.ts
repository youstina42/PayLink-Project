import { getActiveBillers, getBillerServices } from './endpoints';

export interface ServiceBillerInfo {
  billerId: string;
  billerCode: string;
  billerName: string;
  serviceId: string;
  serviceName: string;
}

/**
 * Builds a serviceId -> biller/service lookup map using the existing public Biller Catalog endpoints.
 * Any biller whose services cannot be read is skipped safely so payment history still renders.
 */
export async function loadServiceBillerMap(): Promise<Record<string, ServiceBillerInfo>> {
  const map: Record<string, ServiceBillerInfo> = {};
  try {
    const billers = await getActiveBillers();
    const serviceLists = await Promise.all(
      billers.map(async (biller) => {
        try {
          const services = await getBillerServices(biller.id);
          return { biller, services };
        } catch {
          return { biller, services: [] };
        }
      }),
    );

    for (const { biller, services } of serviceLists) {
      for (const svc of services) {
        map[svc.id] = {
          billerId: biller.id,
          billerCode: biller.code,
          billerName: biller.name,
          serviceId: svc.id,
          serviceName: svc.name,
        };
      }
    }
  } catch {
    // Graceful fallback: payment history remains functional without biller names.
  }
  return map;
}
