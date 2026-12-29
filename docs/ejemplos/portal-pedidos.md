# Portal de pedidos

El portal permite a los clientes consultar y crear pedidos desde Internet. Se considera un sistema de criticidad alta y maneja datos confidenciales.

## Plataforma

- La región principal es spaincentral.
- Los usuarios entran por Azure Front Door, con WAF en modo prevención.
- La aplicación web corre en Azure App Service con managed identity y tres instancias.
- App Service se integra en la VNet vnet-pedidos (10.20.0.0/16), en la subnet snet-app (10.20.1.0/26).
- Los pedidos se guardan en Azure SQL Database. El acceso público a SQL está deshabilitado y se llega por un private endpoint en la subnet snet-datos (10.20.2.0/24).
- Los secretos están en Azure Key Vault.
- Los documentos adjuntos se guardan en una cuenta de Storage que hoy permite acceso público.

## Operación

Los logs de App Service se envían a un workspace de Log Analytics. Todavía no se ha decidido la estrategia de copias de seguridad.
