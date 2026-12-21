# The PostgreSQL server AbcDw's database runs on, with what connections to a SQL Server need: the
# extension tds_fdw and the library it talks to SQL Server through, FreeTDS, set up as AbcDw
# expects. The extension is not installed in a database by this: a superuser does that, with
#   CREATE EXTENSION tds_fdw; GRANT USAGE ON FOREIGN DATA WRAPPER tds_fdw TO <AbcDw's login>;
# or the Administration page does, for a login that may.
#
# It also has what columns of shapes need, the kinds Geography and Geometry: the extension
# PostGIS. A superuser installs it in a database with
#   CREATE EXTENSION postgis;
#
# A server that is not made from this image needs the same: the packages
# postgresql-<major version>-tds-fdw and postgresql-<major version>-postgis-3, and the two files of
# FreeTDS beside this one in /etc/freetds.
FROM postgres:17
RUN apt-get update \
 && apt-get install -y --no-install-recommends "postgresql-$PG_MAJOR-tds-fdw" "postgresql-$PG_MAJOR-postgis-3" \
 && rm -rf /var/lib/apt/lists/*
# A checkout on Windows can end the lines of the two files with a carriage return, which FreeTDS
# would take for part of a setting.
COPY freetds.conf locales.conf /etc/freetds/
RUN sed -i 's/\r$//' /etc/freetds/freetds.conf /etc/freetds/locales.conf
