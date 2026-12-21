-- Makes the AbcDw database and the login AbcDw connects with, when the server's volume is
-- created. It runs as the server's superuser, postgres, which nothing else here signs in as.
--
-- The login, abcdw, is no superuser, as the login of a deployment that others use is not: it
-- owns its database and may create roles, which setting the database up needs for the three
-- roles AbcDw keeps there. What only a superuser can do for it is done here, once:
--
--   the extensions for connections to other PostgreSQL servers are installed, since neither
--   is one a login that is no superuser may install, and the login is let use the first;
--
--   so is the extension for connections to a SQL Server, which the server's image adds, and
--   the login is let use it;
--
--   PostGIS is installed, which the server's image adds too, for columns of shapes;
--
--   the login is let keep the values sent with a statement out of the server's log, which it
--   does for the statement that carries a connection's password.
--
-- The Administration page says, under Engine, when any of this is missing, with the statement
-- that gives it.

CREATE ROLE abcdw LOGIN CREATEROLE PASSWORD 'abcdw_dev_only';
CREATE DATABASE abcdw OWNER abcdw;
GRANT SET ON PARAMETER log_parameter_max_length TO abcdw;

\connect abcdw

CREATE EXTENSION postgres_fdw;
CREATE EXTENSION dblink;
GRANT USAGE ON FOREIGN DATA WRAPPER postgres_fdw TO abcdw;
CREATE EXTENSION tds_fdw;
GRANT USAGE ON FOREIGN DATA WRAPPER tds_fdw TO abcdw;
CREATE EXTENSION postgis;
